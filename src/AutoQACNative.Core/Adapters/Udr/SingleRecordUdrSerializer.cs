using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Binary.Translations;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.Udr;

/// <summary>
/// Validates and serializes a single UDR-repaired major record into standalone uncompressed
/// Bethesda binary record bytes using the target Plugin's <see cref="IReadOnlySeparatedMasterPackage"/>.
/// </summary>
public interface ISingleRecordUdrSerializer
{
    /// <summary>
    /// Pre-validates a winning Master record's raw binary slice with <c>ThrowOnUnknown = true</c>.
    /// Returns <c>null</c> when safe (or when no slice is supplied), or a <see cref="UdrRepairOutcome"/>
    /// with <see cref="UdrRepairStatus.SkippedWithWarning"/> when an unknown subrecord or parse error is detected.
    /// </summary>
    UdrRepairOutcome? PreValidateWinningMasterSlice(
        IMajorRecordGetter winningMasterRecord,
        RecordIdentity identity,
        RawRecordValidationSlice? winningMasterValidationSlice,
        int? passNumber);

    UdrRepairOutcome TrySerialize(
        MajorRecord repairedRecord,
        IMajorRecordGetter winningMasterRecord,
        GameRelease release,
        IReadOnlySeparatedMasterPackage targetMasterReferences,
        RecordIdentity identity,
        RawRecordValidationSlice? winningMasterValidationSlice,
        int? passNumber,
        float? modHeaderVersion,
        out ReadOnlyMemory<byte> serializedRecordBytes);
}

/// <summary>
/// Shared uncompressed single-record UDR serializer implementing:
/// <list type="bullet">
///   <item>Winning-Master <c>ThrowOnUnknown = true</c> unknown-subrecord &amp; parse-error pre-validation.</item>
///   <item>Pre-flight transitive <see cref="FormKey"/> mapping guard against the target Plugin's direct <c>MAST</c> list.</item>
///   <item><c>IsCompressed = false</c> enforcement to bypass Mutagen <c>CompressionExport</c>'s stream-disposal bug.</item>
///   <item><see cref="WritingBundleMasterAccessor"/> <c>[UnsafeAccessor]</c> binding for <c>internal WritingBundle.SeparatedMasterPackage</c>.</item>
/// </list>
/// </summary>
public sealed class SingleRecordUdrSerializer : ISingleRecordUdrSerializer
{
    private readonly ICandidateItmUnknownSubrecordValidator _unknownSubrecordValidator;

    public SingleRecordUdrSerializer(ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null)
    {
        _unknownSubrecordValidator = unknownSubrecordValidator ?? new CandidateItmUnknownSubrecordValidator();
    }

    public UdrRepairOutcome? PreValidateWinningMasterSlice(
        IMajorRecordGetter winningMasterRecord,
        RecordIdentity identity,
        RawRecordValidationSlice? winningMasterValidationSlice,
        int? passNumber)
    {
        ArgumentNullException.ThrowIfNull(winningMasterRecord);
        ArgumentNullException.ThrowIfNull(identity);

        if (winningMasterValidationSlice is null)
        {
            return null;
        }

        var validation = _unknownSubrecordValidator.Validate(
            winningMasterRecord,
            [winningMasterValidationSlice]);

        if (validation.IsSafeToRemove)
        {
            return null;
        }

        var category = validation.Warning?.Category ?? CleaningWarningCategory.RecordParseSkipped;
        var detail = validation.Warning?.Detail ?? validation.Warning?.Message;
        var message = category == CleaningWarningCategory.UnknownSubrecordPreserved
            ? $"Skipped UDR repair for {identity.DisplayLabel}: unknown/unmapped subrecord in winning Master '{winningMasterValidationSlice.SourceModKey.FileName}' ({ExtractUnknownSubrecordHint(validation.Warning?.Message, detail)}); preserved untouched."
            : $"Skipped UDR repair for {identity.DisplayLabel}: winning Master '{winningMasterValidationSlice.SourceModKey.FileName}' failed binary validation; preserved untouched.";

        return new UdrRepairOutcome(
            UdrRepairStatus.SkippedWithWarning,
            new CleaningWarning(
                Category: category,
                Message: message,
                Record: identity,
                PassNumber: passNumber,
                Detail: detail));
    }

    public UdrRepairOutcome TrySerialize(
        MajorRecord repairedRecord,
        IMajorRecordGetter winningMasterRecord,
        GameRelease release,
        IReadOnlySeparatedMasterPackage targetMasterReferences,
        RecordIdentity identity,
        RawRecordValidationSlice? winningMasterValidationSlice,
        int? passNumber,
        float? modHeaderVersion,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        ArgumentNullException.ThrowIfNull(repairedRecord);
        ArgumentNullException.ThrowIfNull(winningMasterRecord);
        ArgumentNullException.ThrowIfNull(targetMasterReferences);
        ArgumentNullException.ThrowIfNull(identity);

        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;

        // 1. Pre-validate winning Master raw binary slice with ThrowOnUnknown = true (if provided)
        var sliceFailure = PreValidateWinningMasterSlice(
            winningMasterRecord,
            identity,
            winningMasterValidationSlice,
            passNumber);
        if (sliceFailure is not null)
        {
            return sliceFailure;
        }

        // 2. Pre-flight guard: verify record FormKey + every transitive FormLink maps into target MAST list
        if (!TryValidateAllFormKeysMappable(repairedRecord, targetMasterReferences, out var unmappableFormKey))
        {
            return new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    Category: CleaningWarningCategory.UnundeletableUdr,
                    Message: $"Skipped UDR repair for {identity.DisplayLabel}: referenced FormKey '{unmappableFormKey}' from transitive Master '{unmappableFormKey.ModKey.FileName}' is absent from target Plugin '{targetMasterReferences.CurrentMod.FileName}' MAST list.",
                    Record: identity,
                    PassNumber: passNumber,
                    Detail: $"Unmappable FormKey: {unmappableFormKey}"));
        }

        // 3. Enforce uncompressed & undeleted before standalone WriteToBinary
        //    (Clearing IsCompressed avoids Mutagen CompressionExport.Dispose() closing BaseStream!)
        repairedRecord.IsDeleted = false;
        repairedRecord.IsCompressed = false;

        try
        {
            var constants = GameConstants.Get(release);
            var bundle = new WritingBundle(constants)
            {
                MasterReferences = targetMasterReferences.Raw,
                ModHeaderVersion = modHeaderVersion,
                StringsWriter = null
            };
            WritingBundleMasterAccessor.SetSeparatedMasterPackage(bundle, targetMasterReferences);

            using var stream = new MemoryStream();
            using (var writer = new MutagenWriter(stream, bundle, dispose: false))
            {
                repairedRecord.WriteToBinary(writer);
            }

            serializedRecordBytes = stream.ToArray();
            return new UdrRepairOutcome(UdrRepairStatus.Repaired);
        }
        catch (UnmappableFormIDException ex)
        {
            serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
            return new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    Category: CleaningWarningCategory.UnundeletableUdr,
                    Message: $"Skipped UDR repair for {identity.DisplayLabel}: FormKey cannot be mapped into target Plugin '{targetMasterReferences.CurrentMod.FileName}' master table.",
                    Record: identity,
                    PassNumber: passNumber,
                    Detail: ex.Message));
        }
    }

    private static bool TryValidateAllFormKeysMappable(
        IMajorRecordGetter record,
        IReadOnlySeparatedMasterPackage targetMasterReferences,
        out FormKey unmappableFormKey)
    {
        if (!record.FormKey.IsNull
            && !targetMasterReferences.TryLookupModKey(record.FormKey.ModKey, reference: true, out _, out _))
        {
            unmappableFormKey = record.FormKey;
            return false;
        }

        foreach (var formLink in record.EnumerateFormLinks(iterateNestedRecords: true))
        {
            var fk = formLink.FormKey;
            if (fk.IsNull)
            {
                continue;
            }

            if (!targetMasterReferences.TryLookupModKey(fk.ModKey, reference: true, out _, out _))
            {
                unmappableFormKey = fk;
                return false;
            }
        }

        unmappableFormKey = FormKey.Null;
        return true;
    }

    private static string ExtractUnknownSubrecordHint(string? validatorMessage, string? detail)
    {
        if (!string.IsNullOrWhiteSpace(validatorMessage))
        {
            var firstQuote = validatorMessage.IndexOf('\'');
            if (firstQuote >= 0)
            {
                var secondQuote = validatorMessage.IndexOf('\'', firstQuote + 1);
                if (secondQuote > firstQuote + 1)
                {
                    return validatorMessage.Substring(firstQuote, secondQuote - firstQuote + 1);
                }
            }
        }

        return string.IsNullOrWhiteSpace(detail) ? "unknown subrecord" : detail;
    }
}
