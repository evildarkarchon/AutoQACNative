using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.Udr;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Meta;
using Noggog;

namespace AutoQACNative.Parity.Tests.Oracle;

/// <summary>
/// Field-level UDR repair verification snapshot extracted directly from a post-clean placed-reference
/// major record. Used by both Layer 3 differential parity and Golden verdict manifests.
/// </summary>
public sealed record RepairedUdrAssertion : IComparable<RepairedUdrAssertion>
{
    public required string FormKey { get; init; }
    public required string Signature { get; init; }
    public bool IsPersistent { get; init; }
    public float? PositionZ { get; init; }
    public bool InitiallyDisabled { get; init; }
    public bool HasXtel { get; init; }
    public uint? XespParentFormId { get; init; }
    public byte? XespFlags { get; init; }

    public int CompareTo(RepairedUdrAssertion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var fkCmp = StringComparer.OrdinalIgnoreCase.Compare(FormKey, other.FormKey);
        return fkCmp != 0 ? fkCmp : StringComparer.Ordinal.Compare(Signature, other.Signature);
    }
}

/// <summary>
/// Result of Layer 3 independent canonical record-level semantic diff.
/// </summary>
public sealed record SemanticDiffResult(
    IReadOnlyList<RepairedUdrAssertion> RepairedUdrs,
    IReadOnlyList<ParityViolation> Violations,
    IReadOnlyList<RecordedDivergence> Divergences)
{
    public bool Passed => Violations.Count == 0;
}

/// <summary>
/// Layer 3 independent canonical record-level semantic diff oracle.
/// Deliberately avoids calling AutoQACNative's own semantic ITM comparator to eliminate circularity.
/// Enforces:
/// <list type="number">
///   <item>Exact byte-for-byte preservation vs. pre-clean input for every untouched record in AutoQACNative's output.</item>
///   <item>Strict field-level equality for every UDR-repaired record.</item>
///   <item>Strict canonical record-level equality vs. xEdit's output outside the closed <see cref="AllowedDivergenceKind"/> allowlist.</item>
/// </list>
/// </summary>
public static class SemanticRecordDiffOracle
{
    private const byte XespOppositeOfParentFlag = 0x01;

    private static readonly RecordType OfstType = new("OFST");
    private static readonly RecordType DataType = new("DATA");
    private static readonly RecordType XtelType = new("XTEL");
    private static readonly RecordType XespType = new("XESP");
    private static readonly RecordType PnamType = new("PNAM");
    private static readonly RecordType RnamType = new("RNAM");
    private static readonly RecordType XclwType = new("XCLW");
    private static readonly RecordType BodtType = new("BODT");
    private static readonly RecordType Bod2Type = new("BOD2");
    private static readonly RecordType XptlType = new("XPTL");
    private static readonly RecordType XlocType = new("XLOC");
    private static readonly RecordType LvloType = new("LVLO");
    private static readonly RecordType MsdkType = new("MSDK");
    private static readonly RecordType MsdvType = new("MSDV");
    private static readonly RecordType AcbsType = new("ACBS");
    private static readonly RecordType NvmiType = new("NVMI");
    private static readonly RecordType NvsiType = new("NVSI");
    private static readonly RecordType NvppType = new("NVPP");
    private static readonly RecordType XprmType = new("XPRM");
    private static readonly RecordType XsclType = new("XSCL");

    public static SemanticDiffResult Compare(
        byte[] inputBytes,
        byte[] autoQacBytes,
        byte[] xEditBytes,
        PluginKey pluginKey,
        TargetGame targetGame,
        PluginCleaningResult? autoQacResult = null,
        OracleComparisonOptions? options = null,
        IPluginFrameScanner? frameScanner = null)
    {
        ArgumentNullException.ThrowIfNull(inputBytes);
        ArgumentNullException.ThrowIfNull(autoQacBytes);
        ArgumentNullException.ThrowIfNull(xEditBytes);

        options ??= OracleComparisonOptions.Default;
        var scanner = frameScanner ?? StructuralParityChecker.GetDefaultScanner();

        var inputIndex = ScanBytes(scanner, inputBytes, pluginKey, targetGame);
        var autoQacIndex = ScanBytes(scanner, autoQacBytes, pluginKey, targetGame);
        var xEditIndex = ScanBytes(scanner, xEditBytes, pluginKey, targetGame);

        return Compare(
            inputBytes,
            inputIndex,
            autoQacBytes,
            autoQacIndex,
            xEditBytes,
            xEditIndex,
            autoQacResult,
            options);
    }

    public static SemanticDiffResult Compare(
        byte[] inputBytes,
        PluginFrameIndex inputIndex,
        byte[] autoQacBytes,
        PluginFrameIndex autoQacIndex,
        byte[] xEditBytes,
        PluginFrameIndex xEditIndex,
        PluginCleaningResult? autoQacResult = null,
        OracleComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(inputBytes);
        ArgumentNullException.ThrowIfNull(inputIndex);
        ArgumentNullException.ThrowIfNull(autoQacBytes);
        ArgumentNullException.ThrowIfNull(autoQacIndex);
        ArgumentNullException.ThrowIfNull(xEditBytes);
        ArgumentNullException.ThrowIfNull(xEditIndex);

        options ??= OracleComparisonOptions.Default;

        var release = StructuralParityChecker.ToGameRelease(autoQacIndex.TargetGame);
        var constants = GameConstants.Get(release);

        var violations = new List<ParityViolation>();
        var divergences = new List<RecordedDivergence>();
        var repairedUdrs = new List<RepairedUdrAssertion>();

        var udrFindingKeys = CollectRepairedUdrKeys(autoQacResult);
        var localizedSkippedKeys = CollectLocalizedMapMarkerSkippedKeys(autoQacResult);

        foreach (var autoRec in autoQacIndex.Records)
        {
            var canonicalKey = SurvivingRecordKey.FormatCanonicalFormKey(autoRec.FormKey);
            var hasInput = inputIndex.TryGetRecord(autoRec.FormKey, out var inputRec);
            var hasXEdit = xEditIndex.TryGetRecord(autoRec.FormKey, out var xEditRec);

            var isUdrRepaired = udrFindingKeys.Contains(autoRec.FormKey)
                || (hasInput && inputRec.IsDeleted && !autoRec.IsDeleted && QacUdrSignatures.IsRepairablePlacedRefSignature(autoRec.Identity.Signature));

            var isUntouchedByteForByte = false;
            var isOfstStrippedWrld = false;

            // 1. Untouched record byte-for-byte fidelity check vs. pre-clean input
            if (!isUdrRepaired)
            {
                if (!hasInput)
                {
                    violations.Add(new ParityViolation(
                        ParityLayer.SemanticRecordDiff,
                        "AUTOQAC_SYNTHESIZED_UNEXPECTED_RECORD",
                        $"AutoQACNative output contains record [{autoRec.Identity.Signature}] {canonicalKey} that did not exist in pre-clean input.",
                        RecordKey: canonicalKey));
                }
                else
                {
                    var inputSlice = SliceRecord(inputBytes, inputRec);
                    var autoSlice = SliceRecord(autoQacBytes, autoRec);

                    if (inputSlice.Span.SequenceEqual(autoSlice.Span))
                    {
                        isUntouchedByteForByte = true;
                    }
                    else if (autoRec.Identity.Signature.Equals("WRLD", StringComparison.Ordinal)
                        && VerifyWrldDiffersOnlyByStrippedOfst(inputSlice, autoSlice, constants))
                    {
                        isOfstStrippedWrld = true;
                    }
                    else
                    {
                        violations.Add(new ParityViolation(
                            ParityLayer.SemanticRecordDiff,
                            "UNTOUCHED_RECORD_BYTE_MISMATCH",
                            $"Untouched record [{autoRec.Identity.Signature}] {canonicalKey} in AutoQACNative output is NOT byte-for-byte identical to pre-clean input (input={inputSlice.Length}B, autoqac={autoSlice.Length}B).",
                            RecordKey: canonicalKey,
                            AutoQacValue: $"{autoSlice.Length} bytes",
                            XEditValue: $"{inputSlice.Length} bytes (pre-clean input)"));
                    }
                }
            }

            if (isUdrRepaired)
            {
                var autoUdr = ExtractRepairedUdrAssertion(autoQacBytes, autoQacIndex, autoRec, constants);
                repairedUdrs.Add(autoUdr);

                if (hasXEdit)
                {
                    CompareRepairedUdrRecord(
                        autoQacBytes,
                        autoQacIndex,
                        autoRec,
                        autoUdr,
                        xEditBytes,
                        xEditIndex,
                        xEditRec,
                        constants,
                        canonicalKey,
                        violations,
                        divergences);
                }

                continue;
            }

            // 2. Semantic comparison against xEdit on all remaining records present in both outputs
            if (!hasXEdit)
            {
                // Layer 2 handles missing/extra surviving records (including deliberate UnknownSubrecordPreserved / MalformedRecordBodyRecovered).
                continue;
            }

            CompareSurvivingRecordPair(
                autoQacBytes,
                autoQacIndex,
                autoRec,
                xEditBytes,
                xEditIndex,
                xEditRec,
                constants,
                canonicalKey,
                isUntouchedByteForByte,
                isOfstStrippedWrld,
                localizedSkippedKeys.Contains(autoRec.FormKey),
                options,
                violations,
                divergences);
        }

        repairedUdrs.Sort();
        return new SemanticDiffResult(repairedUdrs, violations, divergences);
    }

    /// <summary>
    /// Extracts sorted <see cref="RepairedUdrAssertion"/> entries for all UDR-repaired records in
    /// <paramref name="cleanedBytes"/> (compared against <paramref name="inputBytes"/> and/or
    /// <paramref name="cleaningResult"/>). Used by Golden manifest capture and verification.
    /// </summary>
    public static IReadOnlyList<RepairedUdrAssertion> ExtractRepairedUdrAssertions(
        byte[] inputBytes,
        byte[] cleanedBytes,
        PluginKey pluginKey,
        TargetGame targetGame,
        PluginCleaningResult? cleaningResult = null,
        IPluginFrameScanner? frameScanner = null)
    {
        ArgumentNullException.ThrowIfNull(inputBytes);
        ArgumentNullException.ThrowIfNull(cleanedBytes);

        var scanner = frameScanner ?? StructuralParityChecker.GetDefaultScanner();
        var inputIndex = ScanBytes(scanner, inputBytes, pluginKey, targetGame);
        var cleanedIndex = ScanBytes(scanner, cleanedBytes, pluginKey, targetGame);
        var constants = GameConstants.Get(StructuralParityChecker.ToGameRelease(targetGame));

        var udrFindingKeys = CollectRepairedUdrKeys(cleaningResult);
        var results = new List<RepairedUdrAssertion>();

        foreach (var rec in cleanedIndex.Records)
        {
            var isRepaired = udrFindingKeys.Contains(rec.FormKey)
                || (inputIndex.TryGetRecord(rec.FormKey, out var inputRec)
                    && inputRec.IsDeleted
                    && !rec.IsDeleted
                    && QacUdrSignatures.IsRepairablePlacedRefSignature(rec.Identity.Signature));

            if (isRepaired)
            {
                results.Add(ExtractRepairedUdrAssertion(cleanedBytes, cleanedIndex, rec, constants));
            }
        }

        results.Sort();
        return results;
    }

    public static RepairedUdrAssertion ExtractRepairedUdrAssertion(
        byte[] pluginBytes,
        PluginFrameIndex frameIndex,
        FramedRecord record,
        GameConstants constants)
    {
        var slice = SliceRecord(pluginBytes, record);
        var rawFrame = new MajorRecordFrame(constants, slice);
        var workFrame = rawFrame.IsCompressed ? rawFrame.Decompress(out _) : rawFrame;

        var parentGroupType = frameIndex.Groups[record.ParentGroupIndex].GroupType;
        var isPersistent = record.IsPersistent || parentGroupType == PluginGroupType.CellPersistentChildren;
        var initiallyDisabled = (record.RawFlags & UdrConstants.InitiallyDisabledFlag) != 0;

        float? positionZ = null;
        var hasXtel = false;
        uint? xespParentFormId = null;
        byte? xespFlags = null;

        foreach (var pin in workFrame.EnumerateSubrecords())
        {
            if (pin.RecordType == DataType && pin.Content.Length >= 12)
            {
                positionZ = BinaryPrimitives.ReadSingleLittleEndian(pin.Content.Slice(8, 4));
            }
            else if (pin.RecordType == XtelType)
            {
                hasXtel = true;
            }
            else if (pin.RecordType == XespType && pin.Content.Length >= 5)
            {
                // Preserve full 32-bit FormID including master index byte so an incorrect master index
                // (e.g. 0x01000014 instead of 0x00000014 PlayerRef) is caught by Golden and Layer 3 checks.
                xespParentFormId = BinaryPrimitives.ReadUInt32LittleEndian(pin.Content.Slice(0, 4));
                xespFlags = pin.Content[4];
            }
        }

        return new RepairedUdrAssertion
        {
            FormKey = SurvivingRecordKey.FormatCanonicalFormKey(record.FormKey),
            Signature = record.Identity.Signature,
            IsPersistent = isPersistent,
            PositionZ = positionZ,
            InitiallyDisabled = initiallyDisabled,
            HasXtel = hasXtel,
            XespParentFormId = xespParentFormId,
            XespFlags = xespFlags
        };
    }

    private static void CompareRepairedUdrRecord(
        byte[] autoQacBytes,
        PluginFrameIndex autoQacIndex,
        FramedRecord autoRec,
        RepairedUdrAssertion autoUdr,
        byte[] xEditBytes,
        PluginFrameIndex xEditIndex,
        FramedRecord xEditRec,
        GameConstants constants,
        string canonicalKey,
        List<ParityViolation> violations,
        List<RecordedDivergence> divergences)
    {
        var xEditUdr = ExtractRepairedUdrAssertion(xEditBytes, xEditIndex, xEditRec, constants);

        // 1. Deleted flag MUST be cleared
        if (autoRec.IsDeleted)
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_STILL_DELETED",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} still has Deleted flag set in AutoQACNative output.",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "RecordFlags.Deleted",
                AutoQacValue: "true",
                XEditValue: xEditRec.IsDeleted.ToString()));
        }

        // 2. InitiallyDisabled MUST be set and match xEdit
        if (!autoUdr.InitiallyDisabled || autoUdr.InitiallyDisabled != xEditUdr.InitiallyDisabled)
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_INITIALLY_DISABLED_MISMATCH",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} InitiallyDisabled mismatch.",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "RecordFlags.InitiallyDisabled",
                AutoQacValue: autoUdr.InitiallyDisabled.ToString(),
                XEditValue: xEditUdr.InitiallyDisabled.ToString()));
        }

        // 3. Persistent flag preserved and matches xEdit
        if (autoUdr.IsPersistent != xEditUdr.IsPersistent)
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_PERSISTENT_MISMATCH",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} Persistent state mismatch.",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "RecordFlags.Persistent",
                AutoQacValue: autoUdr.IsPersistent.ToString(),
                XEditValue: xEditUdr.IsPersistent.ToString()));
        }

        // 4. All other non-Compressed header flags match strictly
        var autoFlags = autoRec.RawFlags & ~UdrConstants.CompressedFlag;
        var xEditFlags = xEditRec.RawFlags & ~UdrConstants.CompressedFlag;
        if (autoFlags != xEditFlags)
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_FLAGS_MISMATCH",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} header flags differ (excluding Compressed).",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "RecordFlags",
                AutoQacValue: $"0x{autoFlags:X8}",
                XEditValue: $"0x{xEditFlags:X8}"));
        }

        if (autoRec.IsCompressed != xEditRec.IsCompressed)
        {
            divergences.Add(RecordedDivergence.Allowed(
                ParityLayer.SemanticRecordDiff,
                AllowedDivergenceKind.CompressedFlagNormalized,
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} compression bit differs (AutoQAC={autoRec.IsCompressed}, xEdit={xEditRec.IsCompressed}).",
                recordKey: canonicalKey,
                fieldOrSubrecord: "RecordFlags.Compressed"));
        }

        // 5. Position.Z check
        if (!autoUdr.IsPersistent && autoUdr.PositionZ.HasValue
            && !AreFloatsEqual(autoUdr.PositionZ.Value, UdrConstants.DefaultTemporaryUdrZ))
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_TEMPORARY_Z_NOT_MINUS_30000",
                $"Non-persistent UDR record [{autoRec.Identity.Signature}] {canonicalKey} Position.Z must be -30000.",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "DATA\\Position.Z",
                AutoQacValue: autoUdr.PositionZ.Value.ToString("R", CultureInfo.InvariantCulture),
                XEditValue: xEditUdr.PositionZ?.ToString("R", CultureInfo.InvariantCulture) ?? "<absent>"));
        }

        if (!AreNullableFloatsEqual(autoUdr.PositionZ, xEditUdr.PositionZ))
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_POSITION_Z_MISMATCH",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} Position.Z differs from xEdit.",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "DATA\\Position.Z",
                AutoQacValue: autoUdr.PositionZ?.ToString("R", CultureInfo.InvariantCulture) ?? "<absent>",
                XEditValue: xEditUdr.PositionZ?.ToString("R", CultureInfo.InvariantCulture) ?? "<absent>"));
        }

        // 6. XTEL must be absent
        if (autoUdr.HasXtel || autoUdr.HasXtel != xEditUdr.HasXtel)
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_XTEL_MISMATCH",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} XTEL presence mismatch (must be absent).",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "XTEL",
                AutoQacValue: autoUdr.HasXtel ? "present" : "absent",
                XEditValue: xEditUdr.HasXtel ? "present" : "absent"));
        }

        // 7. XESP must point to PlayerRef (0x00000014) with OppositeOfParent (0x01) and match xEdit
        if (autoUdr.XespParentFormId != UdrConstants.PlayerRefFormId || autoUdr.XespParentFormId != xEditUdr.XespParentFormId)
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_XESP_PARENT_MISMATCH",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} XESP Parent FormID must be PlayerRef (0x00000014).",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "XESP\\Parent",
                AutoQacValue: autoUdr.XespParentFormId.HasValue ? $"0x{autoUdr.XespParentFormId.Value:X8}" : "<absent>",
                XEditValue: xEditUdr.XespParentFormId.HasValue ? $"0x{xEditUdr.XespParentFormId.Value:X8}" : "<absent>"));
        }

        if (autoUdr.XespFlags != XespOppositeOfParentFlag || autoUdr.XespFlags != xEditUdr.XespFlags)
        {
            violations.Add(new ParityViolation(
                ParityLayer.SemanticRecordDiff,
                "UDR_XESP_FLAGS_MISMATCH",
                $"UDR record [{autoRec.Identity.Signature}] {canonicalKey} XESP Flags must be 0x01 (Opposite of Parent).",
                RecordKey: canonicalKey,
                FieldOrSubrecord: "XESP\\Flags",
                AutoQacValue: autoUdr.XespFlags.HasValue ? $"0x{autoUdr.XespFlags.Value:X2}" : "<absent>",
                XEditValue: xEditUdr.XespFlags.HasValue ? $"0x{xEditUdr.XespFlags.Value:X2}" : "<absent>"));
        }

        // 8. Compare all remaining subrecords strictly (subrecord order & XESP padding bytes allowed via UntouchedPhysicalLayout;
        //    master-inherited non-UDR subrecords also permit narrow XPRM float-color layout / ClampFormIdOnUntouched).
        var autoFrame = DecompressIfNeeded(new MajorRecordFrame(constants, SliceRecord(autoQacBytes, autoRec)));
        var xEditFrame = DecompressIfNeeded(new MajorRecordFrame(constants, SliceRecord(xEditBytes, xEditRec)));

        CompareSubrecordsStrict(
            autoRec,
            autoFrame,
            xEditFrame,
            autoQacIndex,
            canonicalKey,
            isUntouchedInAutoQac: false,
            isOfstStrippedWrld: false,
            isLocalizedMapMarkerSkipped: false,
            options: OracleComparisonOptions.Default,
            violations,
            divergences,
            allowMasterInheritedUdrSubrecordFixups: true);
    }

    private static void CompareSurvivingRecordPair(
        byte[] autoQacBytes,
        PluginFrameIndex autoQacIndex,
        FramedRecord autoRec,
        byte[] xEditBytes,
        PluginFrameIndex xEditIndex,
        FramedRecord xEditRec,
        GameConstants constants,
        string canonicalKey,
        bool isUntouchedInAutoQac,
        bool isOfstStrippedWrld,
        bool isLocalizedMapMarkerSkipped,
        OracleComparisonOptions options,
        List<ParityViolation> violations,
        List<RecordedDivergence> divergences)
    {
        var autoSlice = SliceRecord(autoQacBytes, autoRec);
        var xEditSlice = SliceRecord(xEditBytes, xEditRec);

        // Fast path: exact byte-for-byte match with xEdit
        if (autoSlice.Span.SequenceEqual(xEditSlice.Span))
        {
            return;
        }

        var autoRawFrame = new MajorRecordFrame(constants, autoSlice);
        var xEditRawFrame = new MajorRecordFrame(constants, xEditSlice);

        if (autoRawFrame.IsCompressed != xEditRawFrame.IsCompressed)
        {
            divergences.Add(RecordedDivergence.Allowed(
                ParityLayer.SemanticRecordDiff,
                AllowedDivergenceKind.CompressedFlagNormalized,
                $"Record [{autoRec.Identity.Signature}] {canonicalKey} compression flag preserved (AutoQAC={autoRawFrame.IsCompressed}, xEdit={xEditRawFrame.IsCompressed}).",
                recordKey: canonicalKey,
                fieldOrSubrecord: "RecordFlags.Compressed"));
        }

        // Compare record flags (excluding Compressed bit)
        var autoFlags = autoRec.RawFlags & ~UdrConstants.CompressedFlag;
        var xEditFlags = xEditRec.RawFlags & ~UdrConstants.CompressedFlag;
        if (autoFlags != xEditFlags)
        {
            var flagXor = autoFlags ^ xEditFlags;

            // Check narrow localized MapMarker UDR guard
            if (options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard)
                && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard, canonicalKey)
                && (isLocalizedMapMarkerSkipped || (autoRec.Identity.Signature == "REFR" && autoQacIndex.Header.IsLocalized))
                && autoRec.IsDeleted
                && !xEditRec.IsDeleted
                && (xEditRec.RawFlags & UdrConstants.InitiallyDisabledFlag) != 0)
            {
                divergences.Add(RecordedDivergence.Deliberate(
                    ParityLayer.SemanticRecordDiff,
                    FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard,
                    $"Localized MapMarker REFR {canonicalKey} kept untouched (Deleted) by AutoQACNative while repaired by xEdit.",
                    recordKey: canonicalKey,
                    fieldOrSubrecord: "RecordFlags"));
                return;
            }

            // Check closed incidental fixup: MasterUpdateFixPersistence (Persistent bit only on untouched record)
            if (isUntouchedInAutoQac && flagXor == UdrConstants.PersistentFlag)
            {
                divergences.Add(RecordedDivergence.IncidentalFixup(
                    ParityLayer.SemanticRecordDiff,
                    XEditIncidentalFixupKind.MasterUpdateFixPersistence,
                    $"xEdit toggled Persistent flag on untouched record [{autoRec.Identity.Signature}] {canonicalKey} (AutoQAC=0x{autoFlags:X8}, xEdit=0x{xEditFlags:X8}).",
                    recordKey: canonicalKey,
                    fieldOrSubrecord: "RecordFlags.Persistent"));
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.SemanticRecordDiff,
                    "RECORD_FLAGS_MISMATCH",
                    $"Record [{autoRec.Identity.Signature}] {canonicalKey} header flags differ (excluding Compressed).",
                    RecordKey: canonicalKey,
                    FieldOrSubrecord: "RecordFlags",
                    AutoQacValue: $"0x{autoFlags:X8}",
                    XEditValue: $"0x{xEditFlags:X8}"));
            }
        }

        // Compare decompressed subrecords strictly
        MajorRecordFrame autoWorkFrame;
        MajorRecordFrame xEditWorkFrame;
        try
        {
            autoWorkFrame = DecompressIfNeeded(autoRawFrame);
            xEditWorkFrame = DecompressIfNeeded(xEditRawFrame);
        }
        catch (Exception ex) when (options.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered)
            && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered, canonicalKey))
        {
            divergences.Add(RecordedDivergence.Deliberate(
                ParityLayer.SemanticRecordDiff,
                FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
                $"Malformed record body preserved by AutoQACNative on [{autoRec.Identity.Signature}] {canonicalKey}: {ex.Message}",
                recordKey: canonicalKey));
            return;
        }

        CompareSubrecordsStrict(
            autoRec,
            autoWorkFrame,
            xEditWorkFrame,
            autoQacIndex,
            canonicalKey,
            isUntouchedInAutoQac,
            isOfstStrippedWrld,
            isLocalizedMapMarkerSkipped,
            options,
            violations,
            divergences);
    }

    private static void CompareSubrecordsStrict(
        FramedRecord autoRec,
        MajorRecordFrame autoFrame,
        MajorRecordFrame xEditFrame,
        PluginFrameIndex autoQacIndex,
        string canonicalKey,
        bool isUntouchedInAutoQac,
        bool isOfstStrippedWrld,
        bool isLocalizedMapMarkerSkipped,
        OracleComparisonOptions options,
        List<ParityViolation> violations,
        List<RecordedDivergence> divergences,
        bool allowMasterInheritedUdrSubrecordFixups = false)
    {
        List<SubrecordEntry> autoSubs;
        List<SubrecordEntry> xEditSubs;
        try
        {
            autoSubs = ReadSubrecords(autoFrame);
            xEditSubs = ReadSubrecords(xEditFrame);
        }
        catch (Exception ex) when (options.HasDeliberate(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered)
            && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered, canonicalKey))
        {
            divergences.Add(RecordedDivergence.Deliberate(
                ParityLayer.SemanticRecordDiff,
                FixtureDeliberateDivergenceKind.MalformedRecordBodyRecovered,
                $"Malformed subrecord framing on [{autoRec.Identity.Signature}] {canonicalKey} recovered fail-safely: {ex.Message}",
                recordKey: canonicalKey));
            return;
        }

        // Fast exact sequence match on decompressed subrecords
        if (AreSubrecordListsByteIdentical(autoSubs, xEditSubs))
        {
            return;
        }

        // Group subrecords by signature preserving per-signature occurrence order
        var autoByType = GroupSubrecordsByType(autoSubs);
        var xEditByType = GroupSubrecordsByType(xEditSubs);

        var allTypes = new SortedSet<RecordType>(Comparer<RecordType>.Create(
            static (a, b) => StringComparer.Ordinal.Compare(a.Type, b.Type)));
        foreach (var key in autoByType.Keys)
        {
            allTypes.Add(key);
        }

        foreach (var key in xEditByType.Keys)
        {
            allTypes.Add(key);
        }

        var hadAnyPayloadDifference = false;
        var handledTypes = new HashSet<RecordType>();

        // Special paired cross-signature fixup: SSE RACE BODT -> BOD2
        if (autoQacIndex.TargetGame == TargetGame.SkyrimSE
            && autoRec.Identity.Signature.Equals("RACE", StringComparison.Ordinal)
            && autoByType.ContainsKey(BodtType) && !xEditByType.ContainsKey(BodtType)
            && !autoByType.ContainsKey(Bod2Type) && xEditByType.ContainsKey(Bod2Type))
        {
            handledTypes.Add(BodtType);
            handledTypes.Add(Bod2Type);
            hadAnyPayloadDifference = true;
            divergences.Add(RecordedDivergence.IncidentalFixup(
                ParityLayer.SemanticRecordDiff,
                XEditIncidentalFixupKind.SseRaceBodtToBod2,
                $"xEdit converted legacy RACE\\BODT to BOD2 on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: "BODT->BOD2"));
        }

        // Special paired FO4 NPC_ MSDK/MSDV lockstep reorder (wbNPCAfterLoad)
        if (autoQacIndex.TargetGame == TargetGame.Fallout4
            && autoRec.Identity.Signature.Equals("NPC_", StringComparison.Ordinal)
            && autoByType.TryGetValue(MsdkType, out var autoMsdk)
            && xEditByType.TryGetValue(MsdkType, out var xEditMsdk)
            && autoByType.TryGetValue(MsdvType, out var autoMsdv)
            && xEditByType.TryGetValue(MsdvType, out var xEditMsdv)
            && AreFo4NpcMorphsLockstepEquivalent(autoMsdk, autoMsdv, xEditMsdk, xEditMsdv))
        {
            var msdkDiffers = !ArePayloadListsEqual(autoMsdk, xEditMsdk);
            var msdvDiffers = !ArePayloadListsEqual(autoMsdv, xEditMsdv);
            if (msdkDiffers || msdvDiffers)
            {
                handledTypes.Add(MsdkType);
                handledTypes.Add(MsdvType);
                hadAnyPayloadDifference = true;
                divergences.Add(RecordedDivergence.IncidentalFixup(
                    ParityLayer.SemanticRecordDiff,
                    XEditIncidentalFixupKind.Fo4LleOrNpcAfterLoad,
                    $"xEdit reordered NPC_ MSDK/MSDV morph keys in lockstep on {canonicalKey}.",
                    recordKey: canonicalKey,
                    fieldOrSubrecord: "MSDK/MSDV"));
            }
        }

        foreach (var sig in allTypes)
        {
            if (handledTypes.Contains(sig))
            {
                continue;
            }

            autoByType.TryGetValue(sig, out var autoList);
            xEditByType.TryGetValue(sig, out var xEditList);
            autoList ??= [];
            xEditList ??= [];

            if (ArePayloadListsEqual(autoList, xEditList))
            {
                continue;
            }

            hadAnyPayloadDifference = true;

            if (TryClassifySubrecordDivergence(
                autoRec,
                autoFrame,
                autoQacIndex,
                canonicalKey,
                sig,
                autoList,
                xEditList,
                autoByType,
                isUntouchedInAutoQac,
                isOfstStrippedWrld,
                isLocalizedMapMarkerSkipped,
                allowMasterInheritedUdrSubrecordFixups,
                options,
                out var divergence))
            {
                divergences.Add(divergence);
            }
            else
            {
                violations.Add(new ParityViolation(
                    ParityLayer.SemanticRecordDiff,
                    "UNCLASSIFIED_SUBRECORD_DIVERGENCE",
                    $"Unclassified subrecord divergence on [{autoRec.Identity.Signature}] {canonicalKey}\\{sig.Type}: AutoQAC has {autoList.Count} occurrence(s), xEdit has {xEditList.Count} occurrence(s).",
                    RecordKey: canonicalKey,
                    FieldOrSubrecord: sig.Type,
                    AutoQacValue: FormatPayloadPreview(autoList),
                    XEditValue: FormatPayloadPreview(xEditList)));
            }
        }

        // If every subrecord type matched byte-for-byte in payload, then only subrecord interleaving order differed.
        if (!hadAnyPayloadDifference)
        {
            divergences.Add(RecordedDivergence.Allowed(
                ParityLayer.SemanticRecordDiff,
                AllowedDivergenceKind.UntouchedPhysicalLayout,
                $"Subrecord ordering preserved on [{autoRec.Identity.Signature}] {canonicalKey} vs. xEdit re-serialization.",
                recordKey: canonicalKey,
                fieldOrSubrecord: "SubrecordOrder"));
        }
    }

    private static bool TryClassifySubrecordDivergence(
        FramedRecord autoRec,
        MajorRecordFrame autoFrame,
        PluginFrameIndex autoQacIndex,
        string canonicalKey,
        RecordType subType,
        List<byte[]> autoList,
        List<byte[]> xEditList,
        Dictionary<RecordType, List<byte[]>> autoByType,
        bool isUntouchedInAutoQac,
        bool isOfstStrippedWrld,
        bool isLocalizedMapMarkerSkipped,
        bool allowMasterInheritedUdrSubrecordFixups,
        OracleComparisonOptions options,
        out RecordedDivergence divergence)
    {
        var recSig = autoRec.Identity.Signature;
        var targetGame = autoQacIndex.TargetGame;

        // 1. WRLD\OFST stripped or untouched-WRLD OFST preserved vs. xEdit OFST rebuild/strip
        if (recSig.Equals("WRLD", StringComparison.Ordinal)
            && subType == OfstType
            && (isOfstStrippedWrld || isUntouchedInAutoQac || (autoList.Count == 0 && xEditList.Count > 0)))
        {
            var reason = isUntouchedInAutoQac && autoList.Count > 0
                ? $"AutoQACNative preserved untouched WRLD\\OFST on {canonicalKey} whereas xEdit rebuilt or stripped OFST."
                : $"AutoQACNative stripped stale WRLD\\OFST on {canonicalKey} whereas xEdit rebuilt OFST.";

            divergence = RecordedDivergence.Allowed(
                ParityLayer.SemanticRecordDiff,
                AllowedDivergenceKind.WorldspaceOfstStripped,
                reason,
                recordKey: canonicalKey,
                fieldOrSubrecord: "OFST");
            return true;
        }

        // 2. Closed XEditIncidentalFixupKind rules
        if (targetGame == TargetGame.SkyrimSE && recSig.Equals("INFO", StringComparison.Ordinal) && subType == PnamType)
        {
            divergence = RecordedDivergence.IncidentalFixup(
                ParityLayer.SemanticRecordDiff,
                XEditIncidentalFixupKind.SseInfoPnamFillOrSort,
                $"xEdit applied SSE INFO\\PNAM fill/sort fixup on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: "PNAM");
            return true;
        }

        if (targetGame == TargetGame.SkyrimSE && recSig.Equals("WRLD", StringComparison.Ordinal) && subType == RnamType)
        {
            divergence = RecordedDivergence.IncidentalFixup(
                ParityLayer.SemanticRecordDiff,
                XEditIncidentalFixupKind.SseWrldRnamCleanup,
                $"xEdit applied SSE WRLD\\RNAM large-ref cleanup on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: "RNAM");
            return true;
        }

        if (recSig.Equals("NAVI", StringComparison.Ordinal)
            && (subType == NvmiType || subType == NvsiType || subType == NvppType))
        {
            divergence = RecordedDivergence.IncidentalFixup(
                ParityLayer.SemanticRecordDiff,
                XEditIncidentalFixupKind.NaviPruning,
                $"xEdit pruned stale NAVI\\{subType.Type} entries on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: subType.Type);
            return true;
        }

        if (targetGame == TargetGame.SkyrimSE && recSig.Equals("CELL", StringComparison.Ordinal))
        {
            if (subType == DataType && IsSseCellOneByteDataExpansion(autoList, xEditList))
            {
                divergence = RecordedDivergence.IncidentalFixup(
                    ParityLayer.SemanticRecordDiff,
                    XEditIncidentalFixupKind.SseCellDataOrXclwFixup,
                    $"xEdit expanded 1-byte CELL\\DATA to 2-byte flags on {canonicalKey}.",
                    recordKey: canonicalKey,
                    fieldOrSubrecord: "DATA");
                return true;
            }

            if (subType == XclwType && IsSseCellXclwFixup(autoList, xEditList))
            {
                divergence = RecordedDivergence.IncidentalFixup(
                    ParityLayer.SemanticRecordDiff,
                    XEditIncidentalFixupKind.SseCellDataOrXclwFixup,
                    $"xEdit applied SSE CELL\\XCLW water-height fixup on {canonicalKey}.",
                    recordKey: canonicalKey,
                    fieldOrSubrecord: "XCLW");
                return true;
            }
        }

        if (targetGame == TargetGame.SkyrimSE
            && recSig.Equals("REFR", StringComparison.Ordinal)
            && subType == XptlType
            && autoList.Count > 0
            && xEditList.Count == 0
            && autoByType.ContainsKey(XlocType))
        {
            divergence = RecordedDivergence.IncidentalFixup(
                ParityLayer.SemanticRecordDiff,
                XEditIncidentalFixupKind.SseRefrXptlRemoval,
                $"xEdit removed REFR\\XPTL when XLOC is present on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: "XPTL");
            return true;
        }

        if (targetGame == TargetGame.Fallout4)
        {
            if ((recSig.Equals("LVLI", StringComparison.Ordinal) || recSig.Equals("LVLN", StringComparison.Ordinal))
                && subType == LvloType
                && autoFrame.FormVersion < 69
                && IsFo4LvloChanceNoneZeroing(autoList, xEditList))
            {
                divergence = RecordedDivergence.IncidentalFixup(
                    ParityLayer.SemanticRecordDiff,
                    XEditIncidentalFixupKind.Fo4LleOrNpcAfterLoad,
                    $"xEdit zeroed LVLO\\ChanceNone (FormVersion {autoFrame.FormVersion} < 69) on {canonicalKey}.",
                    recordKey: canonicalKey,
                    fieldOrSubrecord: "LVLO");
                return true;
            }

            if (recSig.Equals("NPC_", StringComparison.Ordinal)
                && subType == AcbsType
                && IsNpcAcbsLevelMultClamp(autoList, xEditList))
            {
                divergence = RecordedDivergence.IncidentalFixup(
                    ParityLayer.SemanticRecordDiff,
                    XEditIncidentalFixupKind.Fo4LleOrNpcAfterLoad,
                    $"xEdit clamped NPC_\\ACBS\\LevelMult on {canonicalKey}.",
                    recordKey: canonicalKey,
                    fieldOrSubrecord: "ACBS");
                return true;
            }
        }

        // ClampFormIdOnUntouched: strictly 4-byte FormID payload whose out-of-range master index was clamped by xEdit.
        // Also permitted on master-inherited non-UDR subrecords of UDR-repaired records (never on DATA/XESP/XTEL).
        var isNonUdrSubrecord = subType != DataType && subType != XespType && subType != XtelType;
        if ((isUntouchedInAutoQac || (allowMasterInheritedUdrSubrecordFixups && isNonUdrSubrecord))
            && IsClampedFormIdSubrecord(autoList, xEditList, autoQacIndex.Header.DeclaredMasters.Count))
        {
            divergence = RecordedDivergence.IncidentalFixup(
                ParityLayer.SemanticRecordDiff,
                XEditIncidentalFixupKind.ClampFormIdOnUntouched,
                $"xEdit clamped out-of-range master index FormID in {recSig}\\{subType.Type} on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: subType.Type);
            return true;
        }

        // 3. Narrow UntouchedPhysicalLayout equivalences (NO catch-all!)
        // 3a. XESP unused padding bytes [5..7] (bytes [0..4] identical)
        if (subType == XespType && AreXespPayloadsSemanticallyEqual(autoList, xEditList))
        {
            divergence = RecordedDivergence.Allowed(
                ParityLayer.SemanticRecordDiff,
                AllowedDivergenceKind.UntouchedPhysicalLayout,
                $"XESP unused trailing padding bytes [5..7] differ on {canonicalKey} while Parent FormID and Flags match.",
                recordKey: canonicalKey,
                fieldOrSubrecord: "XESP");
            return true;
        }

        // 3b. Signed zero (-0.0f vs +0.0f) in known float-only subrecords
        if (IsKnownFloatSubrecord(recSig, subType) && AreFloatPayloadsEqualIgnoringSignedZero(autoList, xEditList))
        {
            divergence = RecordedDivergence.Allowed(
                ParityLayer.SemanticRecordDiff,
                AllowedDivergenceKind.UntouchedPhysicalLayout,
                $"Float ±0.0 bit-pattern preserved in {recSig}\\{subType.Type} on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: subType.Type);
            return true;
        }

        // 3c. Float-color bit-pattern quantization on known float-color subrecords (e.g. REFR\XPRM color channels)
        if ((isUntouchedInAutoQac || allowMasterInheritedUdrSubrecordFixups)
            && subType == XprmType
            && AreXprmFloatColorsQuantizedEqual(autoList, xEditList))
        {
            divergence = RecordedDivergence.Allowed(
                ParityLayer.SemanticRecordDiff,
                AllowedDivergenceKind.UntouchedPhysicalLayout,
                $"Float-color bit-pattern preserved in {recSig}\\XPRM on {canonicalKey}.",
                recordKey: canonicalKey,
                fieldOrSubrecord: "XPRM");
            return true;
        }

        // 4. Narrow per-fixture deliberate divergences
        if (options.HasDeliberate(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved)
            && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved, canonicalKey)
            && isUntouchedInAutoQac
            && autoList.Count > 0
            && xEditList.Count == 0)
        {
            divergence = RecordedDivergence.Deliberate(
                ParityLayer.SemanticRecordDiff,
                FixtureDeliberateDivergenceKind.UnknownSubrecordPreserved,
                $"AutoQACNative preserved unknown subrecord {subType.Type} verbatim on {canonicalKey} whereas xEdit stripped it.",
                recordKey: canonicalKey,
                fieldOrSubrecord: subType.Type);
            return true;
        }

        if (options.HasDeliberate(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard)
            && options.IsRecordInDeliberateScope(FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard, canonicalKey)
            && isLocalizedMapMarkerSkipped)
        {
            divergence = RecordedDivergence.Deliberate(
                ParityLayer.SemanticRecordDiff,
                FixtureDeliberateDivergenceKind.LocalizedMapMarkerUdrGuard,
                $"Localized MapMarker REFR {canonicalKey}\\{subType.Type} kept untouched by AutoQACNative while repaired by xEdit.",
                recordKey: canonicalKey,
                fieldOrSubrecord: subType.Type);
            return true;
        }

        divergence = default!;
        return false;
    }

    private static bool VerifyWrldDiffersOnlyByStrippedOfst(
        ReadOnlyMemorySlice<byte> inputSlice,
        ReadOnlyMemorySlice<byte> autoSlice,
        GameConstants constants)
    {
        var inputFrame = DecompressIfNeeded(new MajorRecordFrame(constants, inputSlice));
        var autoFrame = DecompressIfNeeded(new MajorRecordFrame(constants, autoSlice));

        var inputFlags = BinaryPrimitives.ReadUInt32LittleEndian(inputFrame.HeaderData.Span.Slice(8, 4)) & ~UdrConstants.CompressedFlag;
        var autoFlags = BinaryPrimitives.ReadUInt32LittleEndian(autoFrame.HeaderData.Span.Slice(8, 4)) & ~UdrConstants.CompressedFlag;
        if (inputFlags != autoFlags)
        {
            return false;
        }

        var inputSubs = ReadSubrecords(inputFrame);
        var autoSubs = ReadSubrecords(autoFrame);

        var inputHadOfst = false;
        var inputWithoutOfst = new List<SubrecordEntry>(inputSubs.Count);
        foreach (var sub in inputSubs)
        {
            if (sub.Type == OfstType)
            {
                inputHadOfst = true;
                continue;
            }

            inputWithoutOfst.Add(sub);
        }

        if (!inputHadOfst)
        {
            return false;
        }

        foreach (var sub in autoSubs)
        {
            if (sub.Type == OfstType)
            {
                return false;
            }
        }

        return AreSubrecordListsByteIdentical(inputWithoutOfst, autoSubs);
    }

    private static bool IsSseCellOneByteDataExpansion(List<byte[]> autoList, List<byte[]> xEditList)
    {
        if (autoList.Count != 1 || xEditList.Count != 1)
        {
            return false;
        }

        var a = autoList[0];
        var x = xEditList[0];
        return a.Length == 1 && x.Length == 2 && a[0] == x[0] && x[1] == 0;
    }

    private static bool IsSseCellXclwFixup(List<byte[]> autoList, List<byte[]> xEditList)
    {
        // Case 1: AutoQAC has no XCLW, xEdit synthesized default float.MaxValue (0x7F7FFFFF)
        if (autoList.Count == 0 && xEditList.Count == 1 && xEditList[0].Length == 4)
        {
            var xVal = BinaryPrimitives.ReadSingleLittleEndian(xEditList[0]);
            return xVal == float.MaxValue || xVal == 0.0f;
        }

        // Case 2: AutoQAC has -float.MaxValue (0xFF7FFFFF), xEdit normalized to 0.0f
        if (autoList.Count == 1 && xEditList.Count == 1 && autoList[0].Length == 4 && xEditList[0].Length == 4)
        {
            var aVal = BinaryPrimitives.ReadSingleLittleEndian(autoList[0]);
            var xVal = BinaryPrimitives.ReadSingleLittleEndian(xEditList[0]);
            return aVal == -float.MaxValue && xVal == 0.0f;
        }

        return false;
    }

    private static bool IsFo4LvloChanceNoneZeroing(List<byte[]> autoList, List<byte[]> xEditList)
    {
        if (autoList.Count != xEditList.Count || autoList.Count == 0)
        {
            return false;
        }

        // FO4 LVLO layout (12 bytes): [u16 Level, u16 Unknown, u32 Reference, u16 Count, u8 ChanceNone, u8 Unused]
        for (var i = 0; i < autoList.Count; i++)
        {
            var a = autoList[i];
            var x = xEditList[i];
            if (a.Length != x.Length || a.Length < 12)
            {
                return false;
            }

            if (x[10] != 0)
            {
                return false;
            }

            for (var b = 0; b < a.Length; b++)
            {
                if (b == 10 || b == 11)
                {
                    continue;
                }

                if (a[b] != x[b])
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsNpcAcbsLevelMultClamp(List<byte[]> autoList, List<byte[]> xEditList)
    {
        if (autoList.Count != 1 || xEditList.Count != 1)
        {
            return false;
        }

        var a = autoList[0];
        var x = xEditList[0];
        if (a.Length != x.Length || a.Length < 10)
        {
            return false;
        }

        // ACBS offset 8..9 is u16 LevelMult (clamped by wbACBSLevelMultAfterLoad to [100, 10000])
        for (var b = 0; b < a.Length; b++)
        {
            if (b is 8 or 9)
            {
                continue;
            }

            if (a[b] != x[b])
            {
                return false;
            }
        }

        var aRaw = BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(8, 2));
        var xRaw = BinaryPrimitives.ReadUInt16LittleEndian(x.AsSpan(8, 2));
        return Math.Clamp(aRaw, (ushort)100, (ushort)10000) == xRaw;
    }

    private static bool AreFo4NpcMorphsLockstepEquivalent(
        List<byte[]> autoMsdk,
        List<byte[]> autoMsdv,
        List<byte[]> xEditMsdk,
        List<byte[]> xEditMsdv)
    {
        if (autoMsdk.Count != 1 || xEditMsdk.Count != 1 || autoMsdv.Count != 1 || xEditMsdv.Count != 1)
        {
            return false;
        }

        var aKeys = autoMsdk[0];
        var xKeys = xEditMsdk[0];
        var aVals = autoMsdv[0];
        var xVals = xEditMsdv[0];

        if (aKeys.Length != xKeys.Length || aVals.Length != xVals.Length || aKeys.Length != aVals.Length || (aKeys.Length % 4) != 0)
        {
            return false;
        }

        var count = aKeys.Length / 4;
        var aPairs = new (uint Key, uint Val)[count];
        var xPairs = new (uint Key, uint Val)[count];

        for (var i = 0; i < count; i++)
        {
            aPairs[i] = (
                BinaryPrimitives.ReadUInt32LittleEndian(aKeys.AsSpan(i * 4, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(aVals.AsSpan(i * 4, 4)));
            xPairs[i] = (
                BinaryPrimitives.ReadUInt32LittleEndian(xKeys.AsSpan(i * 4, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(xVals.AsSpan(i * 4, 4)));
        }

        Array.Sort(aPairs);
        Array.Sort(xPairs);
        return aPairs.SequenceEqual(xPairs);
    }

    private static bool IsClampedFormIdSubrecord(List<byte[]> autoList, List<byte[]> xEditList, int masterCount)
    {
        if (autoList.Count != xEditList.Count || autoList.Count == 0)
        {
            return false;
        }

        var sawClamp = false;
        var maxValidMasterIndex = checked((byte)Math.Min(masterCount, 0xFE));

        for (var i = 0; i < autoList.Count; i++)
        {
            var a = autoList[i];
            var x = xEditList[i];
            if (a.Length != 4 || x.Length != 4)
            {
                return false;
            }

            var aForm = BinaryPrimitives.ReadUInt32LittleEndian(a);
            var xForm = BinaryPrimitives.ReadUInt32LittleEndian(x);
            if (aForm == xForm)
            {
                continue;
            }

            if ((aForm & 0x00FF_FFFFu) != (xForm & 0x00FF_FFFFu))
            {
                return false;
            }

            var aMasterIdx = (byte)(aForm >> 24);
            var xMasterIdx = (byte)(xForm >> 24);
            if (aMasterIdx > maxValidMasterIndex && xMasterIdx == maxValidMasterIndex)
            {
                sawClamp = true;
            }
            else
            {
                return false;
            }
        }

        return sawClamp;
    }

    private static bool AreXespPayloadsSemanticallyEqual(List<byte[]> autoList, List<byte[]> xEditList)
    {
        if (autoList.Count != xEditList.Count || autoList.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < autoList.Count; i++)
        {
            var a = autoList[i];
            var x = xEditList[i];
            if (a.Length != 8 || x.Length != 8)
            {
                return false;
            }

            if (!a.AsSpan(0, 5).SequenceEqual(x.AsSpan(0, 5)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsKnownFloatSubrecord(string recSig, RecordType subType)
    {
        if (subType == XsclType || subType == XclwType)
        {
            return true;
        }

        if (subType == DataType && QacUdrSignatures.IsRepairablePlacedRefSignature(recSig))
        {
            return true;
        }

        return false;
    }

    private static bool AreFloatPayloadsEqualIgnoringSignedZero(List<byte[]> autoList, List<byte[]> xEditList)
    {
        if (autoList.Count != xEditList.Count || autoList.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < autoList.Count; i++)
        {
            var a = autoList[i];
            var x = xEditList[i];
            if (a.Length != x.Length || (a.Length % 4) != 0)
            {
                return false;
            }

            for (var off = 0; off < a.Length; off += 4)
            {
                var af = BinaryPrimitives.ReadSingleLittleEndian(a.AsSpan(off, 4));
                var xf = BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(off, 4));
                if (!AreFloatsEqual(af, xf))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool AreXprmFloatColorsQuantizedEqual(List<byte[]> autoList, List<byte[]> xEditList)
    {
        if (autoList.Count != xEditList.Count || autoList.Count == 0)
        {
            return false;
        }

        // XPRM (32 bytes): Bounds (3x f32 @ 0..11), Color RGB (3x f32 @ 12..23), Unknown/Alpha (f32 @ 24..27), Type (u32 @ 28..31)
        for (var i = 0; i < autoList.Count; i++)
        {
            var a = autoList[i];
            var x = xEditList[i];
            if (a.Length != 32 || x.Length != 32)
            {
                return false;
            }

            // Bounds and Type must match strictly (allowing only +-0.0 on bounds floats)
            for (var off = 0; off < 12; off += 4)
            {
                if (!AreFloatsEqual(
                    BinaryPrimitives.ReadSingleLittleEndian(a.AsSpan(off, 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(off, 4))))
                {
                    return false;
                }
            }

            if (!a.AsSpan(28, 4).SequenceEqual(x.AsSpan(28, 4)))
            {
                return false;
            }

            // Color RGBA float channels @ 12..27 must quantize to the same 0..255 byte
            for (var off = 12; off < 28; off += 4)
            {
                var af = BinaryPrimitives.ReadSingleLittleEndian(a.AsSpan(off, 4));
                var xf = BinaryPrimitives.ReadSingleLittleEndian(x.AsSpan(off, 4));
                if (QuantizeFloatColorChannel(af) != QuantizeFloatColorChannel(xf))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static byte QuantizeFloatColorChannel(float value)
    {
        if (float.IsNaN(value))
        {
            return 0;
        }

        var scaled = Math.Clamp(value * 255.0f, 0.0f, 255.0f);
        return (byte)MathF.Round(scaled, MidpointRounding.AwayFromZero);
    }

    private static bool AreFloatsEqual(float a, float b)
    {
        if (a == 0.0f && b == 0.0f)
        {
            return true;
        }

        return BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
    }

    private static bool AreNullableFloatsEqual(float? a, float? b)
    {
        if (!a.HasValue && !b.HasValue)
        {
            return true;
        }

        if (!a.HasValue || !b.HasValue)
        {
            return false;
        }

        return AreFloatsEqual(a.Value, b.Value);
    }

    private static MajorRecordFrame DecompressIfNeeded(MajorRecordFrame frame)
        => frame.IsCompressed ? frame.Decompress(out _) : frame;

    private static ReadOnlyMemorySlice<byte> SliceRecord(byte[] bytes, FramedRecord record)
        => new(bytes, checked((int)record.StartOffset), checked((int)record.Length));

    private static List<SubrecordEntry> ReadSubrecords(MajorRecordFrame frame)
    {
        var list = new List<SubrecordEntry>();
        foreach (var pin in frame.EnumerateSubrecords())
        {
            list.Add(new SubrecordEntry(pin.RecordType, pin.Content.ToArray()));
        }

        return list;
    }

    private static Dictionary<RecordType, List<byte[]>> GroupSubrecordsByType(List<SubrecordEntry> entries)
    {
        var dict = new Dictionary<RecordType, List<byte[]>>();
        foreach (var entry in entries)
        {
            if (!dict.TryGetValue(entry.Type, out var list))
            {
                list = [];
                dict[entry.Type] = list;
            }

            list.Add(entry.Payload);
        }

        return dict;
    }

    private static bool AreSubrecordListsByteIdentical(List<SubrecordEntry> a, List<SubrecordEntry> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Type != b[i].Type || !a[i].Payload.AsSpan().SequenceEqual(b[i].Payload))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ArePayloadListsEqual(List<byte[]> a, List<byte[]> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (!a[i].AsSpan().SequenceEqual(b[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<PluginFormKey> CollectRepairedUdrKeys(PluginCleaningResult? result)
    {
        var set = new HashSet<PluginFormKey>();
        if (result is null)
        {
            return set;
        }

        foreach (var finding in result.Findings)
        {
            if (finding.Category == CleaningFindingCategory.Udr
                && finding.Action == CleaningFindingAction.UndeletedAndDisabled
                && finding.Record is { } rec)
            {
                set.Add(new PluginFormKey(rec.OriginatingPlugin, rec.FormId));
            }
        }

        return set;
    }

    private static HashSet<PluginFormKey> CollectLocalizedMapMarkerSkippedKeys(PluginCleaningResult? result)
    {
        var set = new HashSet<PluginFormKey>();
        if (result is null)
        {
            return set;
        }

        foreach (var warning in result.Warnings)
        {
            if (warning.Category == CleaningWarningCategory.LocalizedMapMarkerSkipped
                && warning.Record is { } rec)
            {
                set.Add(new PluginFormKey(rec.OriginatingPlugin, rec.FormId));
            }
        }

        return set;
    }

    private static PluginFrameIndex ScanBytes(
        IPluginFrameScanner scanner,
        byte[] bytes,
        PluginKey pluginKey,
        TargetGame targetGame)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        return scanner.Scan(ms, pluginKey, targetGame);
    }

    private static string FormatPayloadPreview(List<byte[]> payloads)
    {
        if (payloads.Count == 0)
        {
            return "<absent>";
        }

        var first = payloads[0];
        var previewLen = Math.Min(first.Length, 16);
        var hex = Convert.ToHexString(first.AsSpan(0, previewLen));
        var suffix = first.Length > previewLen ? "..." : string.Empty;
        return payloads.Count == 1
            ? $"{first.Length}B [0x{hex}{suffix}]"
            : $"{payloads.Count}x (first={first.Length}B [0x{hex}{suffix}])";
    }

    private readonly record struct SubrecordEntry(RecordType Type, byte[] Payload);
}
