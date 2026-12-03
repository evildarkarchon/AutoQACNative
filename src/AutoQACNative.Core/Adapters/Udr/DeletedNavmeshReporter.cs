using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.Udr;

/// <summary>
/// Orthogonal report emitted when a deleted <c>NAVM</c> record is detected during Quick Auto Clean.
/// Deleted navmeshes are never modified; they are surfaced as both a <see cref="CleaningFinding"/>
/// (<see cref="CleaningFindingAction.Reported"/>) and a <see cref="CleaningWarning"/>.
/// </summary>
public sealed record DeletedNavmeshReport(
    CleaningFinding Finding,
    CleaningWarning Warning);

/// <summary>
/// Detects deleted <c>NAVM</c> records and constructs orthogonal structured findings and warnings
/// without ever modifying the record.
/// </summary>
public interface IDeletedNavmeshReporter
{
    bool TryReportDeletedNavmesh(
        IMajorRecordGetter record,
        int passNumber,
        out DeletedNavmeshReport? report);

    bool TryReportDeletedNavmesh(
        FormKey formKey,
        RecordType signature,
        bool isDeleted,
        string? editorId,
        int passNumber,
        out DeletedNavmeshReport? report);

    bool TryReportDeletedNavmesh(
        RecordIdentity record,
        bool isDeleted,
        int passNumber,
        out DeletedNavmeshReport? report);
}

/// <summary>
/// Default orthogonal deleted-<c>NAVM</c> detector and reporter.
/// </summary>
public sealed class DeletedNavmeshReporter : IDeletedNavmeshReporter
{
    public static DeletedNavmeshReporter Instance { get; } = new();

    public bool TryReportDeletedNavmesh(
        IMajorRecordGetter record,
        int passNumber,
        out DeletedNavmeshReport? report)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (!record.IsDeleted)
        {
            report = null;
            return false;
        }

        var signature = QacUdrSignatures.ResolveRecordType(record);
        return TryReportDeletedNavmesh(
            record.FormKey,
            signature,
            isDeleted: true,
            record.EditorID,
            passNumber,
            out report);
    }

    public bool TryReportDeletedNavmesh(
        FormKey formKey,
        RecordType signature,
        bool isDeleted,
        string? editorId,
        int passNumber,
        out DeletedNavmeshReport? report)
    {
        if (!isDeleted || !QacUdrSignatures.IsNavmeshSignature(signature))
        {
            report = null;
            return false;
        }

        var identity = formKey.ToRecordIdentity(signature.Type, editorId);
        return TryReportDeletedNavmesh(identity, isDeleted: true, passNumber, out report);
    }

    public bool TryReportDeletedNavmesh(
        RecordIdentity record,
        bool isDeleted,
        int passNumber,
        out DeletedNavmeshReport? report)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (!isDeleted || !QacUdrSignatures.IsNavmeshSignature(record.Signature))
        {
            report = null;
            return false;
        }

        if (passNumber < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(passNumber), passNumber, "Pass number must be >= 1.");
        }

        const string detail = "Deleted NAVM records cannot be safely undeleted by Quick Auto Clean and are left untouched.";
        var message = $"Deleted NAVM {record.DisplayLabel} cannot be undeleted; left untouched and reported as a warning.";

        var finding = new CleaningFinding(
            Category: CleaningFindingCategory.DeletedNavmesh,
            PassNumber: passNumber,
            Record: record,
            Action: CleaningFindingAction.Reported,
            Detail: detail);

        var warning = new CleaningWarning(
            Category: CleaningWarningCategory.DeletedNavmesh,
            Message: message,
            Record: record,
            PassNumber: passNumber,
            Detail: detail);

        report = new DeletedNavmeshReport(finding, warning);
        return true;
    }
}
