using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Filter chips for the executed Plugins master list on the Report view.
/// </summary>
public enum ReportPluginFilterKind
{
    All = 0,
    Changed = 1,
    Warnings = 2,
    FailedAndSkipped = 3
}

/// <summary>
/// Canonical display label and string parsing helpers for <see cref="ReportPluginFilterKind"/>.
/// </summary>
public static class ReportPluginFilterLabels
{
    public const string All = "All";
    public const string Changed = "Changed";
    public const string Warnings = "Warnings";
    public const string FailedAndSkipped = "Failed & Skipped";

    public static string ToDisplayLabel(ReportPluginFilterKind kind) => kind switch
    {
        ReportPluginFilterKind.All => All,
        ReportPluginFilterKind.Changed => Changed,
        ReportPluginFilterKind.Warnings => Warnings,
        ReportPluginFilterKind.FailedAndSkipped => FailedAndSkipped,
        _ => All
    };

    public static bool TryParse(string? label, out ReportPluginFilterKind kind)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            kind = ReportPluginFilterKind.All;
            return false;
        }

        var trimmed = label.Trim();
        if (trimmed.Equals(All, StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportPluginFilterKind.All;
            return true;
        }

        if (trimmed.Equals(Changed, StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportPluginFilterKind.Changed;
            return true;
        }

        if (trimmed.Equals(Warnings, StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportPluginFilterKind.Warnings;
            return true;
        }

        if (trimmed.Equals(FailedAndSkipped, StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("FailedAndSkipped", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Failed / Skipped", StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportPluginFilterKind.FailedAndSkipped;
            return true;
        }

        kind = ReportPluginFilterKind.All;
        return false;
    }
}

/// <summary>
/// Filter chips for the affected-record DataGrid on the Report → Records tab.
/// </summary>
public enum ReportRecordFilterKind
{
    All = 0,
    Itm = 1,
    Udr = 2,
    DeletedNavmesh = 3,
    Warnings = 4
}

/// <summary>
/// Canonical display label and string parsing helpers for <see cref="ReportRecordFilterKind"/>.
/// </summary>
public static class ReportRecordFilterLabels
{
    public const string All = "All";
    public const string Itm = "ITM";
    public const string Udr = "UDR";
    public const string DeletedNavmesh = "Deleted NAVM";
    public const string Warnings = "Warnings";

    public static string ToDisplayLabel(ReportRecordFilterKind kind) => kind switch
    {
        ReportRecordFilterKind.All => All,
        ReportRecordFilterKind.Itm => Itm,
        ReportRecordFilterKind.Udr => Udr,
        ReportRecordFilterKind.DeletedNavmesh => DeletedNavmesh,
        ReportRecordFilterKind.Warnings => Warnings,
        _ => All
    };

    public static bool TryParse(string? label, out ReportRecordFilterKind kind)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            kind = ReportRecordFilterKind.All;
            return false;
        }

        var trimmed = label.Trim();
        if (trimmed.Equals(All, StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportRecordFilterKind.All;
            return true;
        }

        if (trimmed.Equals(Itm, StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportRecordFilterKind.Itm;
            return true;
        }

        if (trimmed.Equals(Udr, StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportRecordFilterKind.Udr;
            return true;
        }

        if (trimmed.Equals(DeletedNavmesh, StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("DeletedNavmesh", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("NAVM", StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportRecordFilterKind.DeletedNavmesh;
            return true;
        }

        if (trimmed.Equals(Warnings, StringComparison.OrdinalIgnoreCase))
        {
            kind = ReportRecordFilterKind.Warnings;
            return true;
        }

        kind = ReportRecordFilterKind.All;
        return false;
    }
}

/// <summary>
/// Detail tabs inside the Report view's right-hand Plugin browser.
/// </summary>
public enum ReportDetailTab
{
    Summary = 0,
    Records = 1,
    Warnings = 2
}

/// <summary>
/// Event arguments raised when the user clicks "Run Live Clean with Same Queue" on a Dry Run report,
/// allowing the host shell to hand the verified Plugin queue to <see cref="CleanViewModel"/> and switch to Clean.
/// </summary>
public sealed class DryRunLiveCleanRequestedEventArgs : EventArgs
{
    public DryRunLiveCleanRequestedEventArgs(
        TargetGame targetGame,
        string? originalDataDirectory,
        string? activeDataDirectory,
        IReadOnlyList<PluginKey> availablePlugins,
        IReadOnlyList<PluginKey> missingPlugins,
        bool isDataDirectoryChanged,
        string? notice)
    {
        TargetGame = targetGame;
        OriginalDataDirectory = originalDataDirectory;
        ActiveDataDirectory = activeDataDirectory;
        AvailablePlugins = availablePlugins ?? Array.Empty<PluginKey>();
        MissingPlugins = missingPlugins ?? Array.Empty<PluginKey>();
        IsDataDirectoryChanged = isDataDirectoryChanged;
        Notice = notice;
    }

    public TargetGame TargetGame { get; }

    public string? OriginalDataDirectory { get; }

    public string? ActiveDataDirectory { get; }

    public IReadOnlyList<PluginKey> AvailablePlugins { get; }

    public IReadOnlyList<PluginKey> MissingPlugins { get; }

    public bool IsDataDirectoryChanged { get; }

    public string? Notice { get; }
}

/// <summary>
/// Event arguments raised after "Undo Whole Run" finishes restoring a Backup from the Report view.
/// </summary>
public sealed class ReportBackupRestoredEventArgs : EventArgs
{
    public ReportBackupRestoredEventArgs(
        TargetGame targetGame,
        Guid? backupRunId,
        string backupDirectory,
        BackupRestoreResult result)
    {
        TargetGame = targetGame;
        BackupRunId = backupRunId;
        BackupDirectory = backupDirectory;
        Result = result ?? throw new ArgumentNullException(nameof(result));
    }

    public TargetGame TargetGame { get; }

    public Guid? BackupRunId { get; }

    public string BackupDirectory { get; }

    public BackupRestoreResult Result { get; }
}
