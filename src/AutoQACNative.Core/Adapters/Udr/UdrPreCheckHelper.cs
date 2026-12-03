using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Exceptions;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.Udr;

/// <summary>
/// Shared game-agnostic pre-validation gates executed before concrete Skyrim/Fallout 4
/// placed-reference UDR mutations and single-record serialization.
/// </summary>
public static class UdrPreCheckHelper
{
    /// <summary>
    /// Validates common QAC UDR preconditions (Deleted flag, 12-signature whitelist, deleted NAVM
    /// defensive skip, injected record check, non-null / non-deleted / non-partial winning Master).
    /// Returns <c>true</c> if the record is eligible to proceed to game-specific placed-ref mutation;
    /// otherwise returns <c>false</c> with the final <see cref="UdrRepairOutcome"/>.
    /// </summary>
    public static bool TryValidatePreconditions(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter? winningMasterRecord,
        UdrRepairContext context,
        out RecordType signature,
        out RecordIdentity identity,
        out UdrRepairOutcome? earlyOutcome)
    {
        ArgumentNullException.ThrowIfNull(deletedRecord);
        ArgumentNullException.ThrowIfNull(context);

        signature = QacUdrSignatures.ResolveRecordType(deletedRecord);
        identity = deletedRecord.FormKey.ToRecordIdentity(signature.Type, deletedRecord.EditorID);

        if (!deletedRecord.IsDeleted)
        {
            earlyOutcome = new UdrRepairOutcome(UdrRepairStatus.NotApplicable);
            return false;
        }

        if (!QacUdrSignatures.IsQacUdrCandidateSignature(signature))
        {
            earlyOutcome = new UdrRepairOutcome(UdrRepairStatus.NotApplicable);
            return false;
        }

        if (QacUdrSignatures.IsNavmeshSignature(signature))
        {
            DeletedNavmeshReporter.Instance.TryReportDeletedNavmesh(
                identity,
                isDeleted: true,
                context.PassNumber,
                out var navmReport);

            earlyOutcome = new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                navmReport!.Warning);
            return false;
        }

        if (deletedRecord.FormKey.IsNull || deletedRecord.FormKey.ModKey == context.TargetModKey)
        {
            earlyOutcome = new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    Category: CleaningWarningCategory.UnundeletableUdr,
                    Message: $"Skipped UDR repair for {identity.DisplayLabel}: deleted reference originates in target Plugin '{context.TargetModKey.FileName}' (new or injected record) and cannot be restored from a Master.",
                    Record: identity,
                    PassNumber: context.PassNumber));
            return false;
        }

        if (winningMasterRecord is null)
        {
            earlyOutcome = new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    Category: CleaningWarningCategory.UnundeletableUdr,
                    Message: $"Skipped UDR repair for {identity.DisplayLabel}: no qualifying non-deleted, non-partial Master override exists among declared Masters (injected or missing Master record).",
                    Record: identity,
                    PassNumber: context.PassNumber));
            return false;
        }

        if (winningMasterRecord.IsDeleted
            || ((uint)winningMasterRecord.MajorRecordFlagsRaw & UdrConstants.PartialFormFlag) != 0)
        {
            earlyOutcome = new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    Category: CleaningWarningCategory.UnundeletableUdr,
                    Message: $"Skipped UDR repair for {identity.DisplayLabel}: winning Master record is deleted or a PartialForm and cannot be restored.",
                    Record: identity,
                    PassNumber: context.PassNumber));
            return false;
        }

        var masterSignature = QacUdrSignatures.ResolveRecordType(winningMasterRecord);
        if (masterSignature != signature)
        {
            earlyOutcome = new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    Category: CleaningWarningCategory.UnundeletableUdr,
                    Message: $"Skipped UDR repair for {identity.DisplayLabel}: winning Master record signature '{masterSignature.Type}' does not match deleted record signature '{signature.Type}'.",
                    Record: identity,
                    PassNumber: context.PassNumber));
            return false;
        }

        earlyOutcome = null;
        return true;
    }

    public static UdrRepairOutcome CreateDanglingBaseOutcome(
        RecordIdentity identity,
        FormKey baseFormKey,
        int passNumber)
        => new(
            UdrRepairStatus.SkippedWithWarning,
            new CleaningWarning(
                Category: CleaningWarningCategory.UnundeletableUdr,
                Message: $"Skipped UDR repair for {identity.DisplayLabel}: base record '{baseFormKey}' could not be resolved in loaded Masters (dangling base reference).",
                Record: identity,
                PassNumber: passNumber,
                Detail: $"Unresolved Base FormKey: {baseFormKey}"));

    public static UdrRepairOutcome CreateLocalizedMapMarkerOutcome(
        RecordIdentity identity,
        ModKey targetModKey,
        int passNumber)
        => new(
            UdrRepairStatus.SkippedWithWarning,
            new CleaningWarning(
                Category: CleaningWarningCategory.LocalizedMapMarkerSkipped,
                Message: $"Skipped UDR repair for {identity.DisplayLabel}: localized Plugin '{targetModKey.FileName}' cannot rewrite PlacedObject.MapMarker (FULL) without allocating a new .STRINGS ID.",
                Record: identity,
                PassNumber: passNumber,
                Detail: "Localized PlacedObject.MapMarker (XMRK/FULL) guarded against .STRINGS table corruption."));

    public static bool IsPersistentReference(int restoredMajorRecordFlagsRaw, UdrRepairContext context)
        => (((uint)restoredMajorRecordFlagsRaw & UdrConstants.PersistentFlag) != 0)
            || context.IsDeletedRecordPersistent;

    public static int ApplyUdrFlags(int restoredMajorRecordFlagsRaw)
    {
        var flags = (uint)restoredMajorRecordFlagsRaw;
        flags &= ~UdrConstants.DeletedFlag;
        flags &= ~UdrConstants.CompressedFlag;
        flags |= UdrConstants.InitiallyDisabledFlag;
        return unchecked((int)flags);
    }

    /// <summary>
    /// Returns <c>true</c> for isolated Mutagen record/subrecord binary parse exceptions that should
    /// demote a UDR candidate to <see cref="UdrRepairStatus.SkippedWithWarning"/> rather than aborting
    /// cleaning (Issue #5 §5).
    /// </summary>
    public static bool IsRecoverableMasterParseException(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is SubrecordException
                or RecordException
                or MissingRecordException
                or MalformedDataException
                or EndOfStreamException
                or InvalidDataException
                or ArgumentException
                or ArgumentOutOfRangeException
                or OverflowException)
            {
                return true;
            }
        }

        return false;
    }

    public static UdrRepairOutcome CreateMasterParseFailureOutcome(
        RecordIdentity identity,
        int passNumber,
        Exception ex)
        => new(
            UdrRepairStatus.SkippedWithWarning,
            new CleaningWarning(
                Category: CleaningWarningCategory.RecordParseSkipped,
                Message: $"Skipped UDR repair for {identity.DisplayLabel}: winning Master record failed to parse ({ex.GetType().Name}); preserved untouched.",
                Record: identity,
                PassNumber: passNumber,
                Detail: ex.Message));
}
