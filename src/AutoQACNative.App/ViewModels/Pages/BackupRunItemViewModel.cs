using System.Globalization;
using System.Windows.Input;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Presentation ViewModel for an indexed Backup run card displayed in the Backups view.
/// </summary>
public sealed class BackupRunItemViewModel
{
    public BackupRunItemViewModel(
        BackupRunInfo runInfo,
        string? activeDataDirectory,
        ICommand undoCommand,
        ICommand deleteCommand,
        ICommand restorePluginCommand)
    {
        ArgumentNullException.ThrowIfNull(runInfo);
        ArgumentNullException.ThrowIfNull(undoCommand);
        ArgumentNullException.ThrowIfNull(deleteCommand);
        ArgumentNullException.ThrowIfNull(restorePluginCommand);

        RunInfo = runInfo;
        RunDirectoryPath = runInfo.RunDirectoryPath;
        FolderName = runInfo.FolderName;
        RunId = runInfo.Manifest.RunId;
        ShortRunId = RunId.ToString("N")[..8];
        TargetGame = runInfo.Manifest.TargetGame;
        CreatedAtUtc = runInfo.Manifest.CreatedAtUtc;
        CreatedAtDisplay = CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        SourceDataPath = runInfo.Manifest.DataPath;
        TotalSizeBytes = runInfo.TotalSizeBytes;
        FormattedTotalSize = BackupFormatting.FormatByteSize(runInfo.TotalSizeBytes);

        if (!string.IsNullOrWhiteSpace(activeDataDirectory))
        {
            var normalizedActive = NormalizePathForComparison(activeDataDirectory);
            var normalizedSource = NormalizePathForComparison(runInfo.Manifest.DataPath);
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            IsDataPathMismatch = !normalizedActive.Equals(normalizedSource, comparison);
        }

        Plugins = runInfo.Plugins
            .Select(pluginStatus => new BackupPluginItemViewModel(runInfo.RunDirectoryPath, pluginStatus, restorePluginCommand))
            .ToArray();

        PluginCount = Plugins.Count;
        PluginCountDisplay = PluginCount == 1
            ? "1 Plugin"
            : string.Create(CultureInfo.InvariantCulture, $"{PluginCount} Plugins");
        TotalItmRemoved = Plugins.Sum(static p => p.ItmRemoved);
        TotalUdrRepaired = Plugins.Sum(static p => p.UdrRepaired);
        RunChangesSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"{PluginCountDisplay}  •  {TotalItmRemoved} ITM  •  {TotalUdrRepaired} UDR  •  {FormattedTotalSize}");

        UndoCommand = undoCommand;
        DeleteCommand = deleteCommand;
        UndoRunAutomationName = $"Undo Whole Run {FolderName}";
        DeleteRunAutomationName = $"Delete Backup Run {FolderName}";
    }

    public BackupRunInfo RunInfo { get; }

    public string RunDirectoryPath { get; }

    public string FolderName { get; }

    public Guid RunId { get; }

    public string ShortRunId { get; }

    public TargetGame TargetGame { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public string CreatedAtDisplay { get; }

    public string SourceDataPath { get; }

    public bool IsDataPathMismatch { get; }

    public long TotalSizeBytes { get; }

    public string FormattedTotalSize { get; }

    public int PluginCount { get; }

    public string PluginCountDisplay { get; }

    public int TotalItmRemoved { get; }

    public int TotalUdrRepaired { get; }

    public string RunChangesSummary { get; }

    public IReadOnlyList<BackupPluginItemViewModel> Plugins { get; }

    public ICommand UndoCommand { get; }

    public ICommand DeleteCommand { get; }

    public string UndoRunAutomationName { get; }

    public string DeleteRunAutomationName { get; }

    private static string NormalizePathForComparison(string path)
    {
        var trimmed = path.Trim();
        try
        {
            trimmed = Path.GetFullPath(trimmed);
        }
        catch
        {
            // Keep trimmed original when path contains non-local/synthetic test segments.
        }

        return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
