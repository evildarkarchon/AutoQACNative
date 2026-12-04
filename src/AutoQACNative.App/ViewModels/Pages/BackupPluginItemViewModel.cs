using System.Globalization;
using System.Windows.Input;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Presentation ViewModel for a single backed-up Plugin row inside a Backup run card.
/// </summary>
public sealed class BackupPluginItemViewModel
{
    public BackupPluginItemViewModel(
        string runDirectoryPath,
        BackupPluginStatus status,
        ICommand restoreCommand)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runDirectoryPath);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(restoreCommand);

        RunDirectoryPath = runDirectoryPath;
        Entry = status.Entry;
        Plugin = status.Entry.Plugin;
        PluginFileName = status.Entry.PluginFileName;
        BackupFilePath = status.BackupFilePath;
        BackupFileExists = status.BackupFileExists;
        DiskState = status.DiskState;
        CurrentDiskCrc32 = status.CurrentDiskCrc32;
        RestoreCommand = restoreCommand;

        FormattedPreCleanCrc32 = status.Entry.FormattedPreCleanCrc32;
        FormattedPostCleanCrc32 = status.Entry.FormattedPostCleanCrc32;
        CrcTransitionDisplay = $"{FormattedPreCleanCrc32} → {FormattedPostCleanCrc32}";
        FormattedCurrentDiskCrc32 = status.CurrentDiskCrc32 is { } crc ? $"0x{crc:X8}" : null;
        FormattedFileSize = BackupFormatting.FormatByteSize(status.Entry.PreCleanFileSize);
        ChangesSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"ITM: {status.Entry.ItmRemoved}  •  UDR: {status.Entry.UdrRepaired}");

        RestoredAtUtc = status.Entry.RestoredAtUtc;
        WasRestored = RestoredAtUtc.HasValue;
        RestoredDisplayText = RestoredAtUtc is { } restored
            ? $"Restored {restored.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}"
            : null;

        CleanedMasterDependencies = status.Entry.CleanedMasterDependencies;
        HasCleanedMasterDependencies = CleanedMasterDependencies.Count > 0;
        MasterDependenciesSummary = HasCleanedMasterDependencies
            ? $"Cleaned after Master(s): {string.Join(", ", CleanedMasterDependencies)}"
            : null;

        RestoreButtonAutomationName = $"Restore {PluginFileName}";
        RestoreButtonTooltip = BackupFileExists
            ? $"Verify pre-clean CRC-32 integrity and restore {PluginFileName} from this Backup."
            : $"Backup file for {PluginFileName} is missing from disk (integrity check will fail).";
    }

    public string RunDirectoryPath { get; }

    public BackupPluginEntry Entry { get; }

    public PluginKey Plugin { get; }

    public string PluginFileName { get; }

    public string BackupFilePath { get; }

    public bool BackupFileExists { get; }

    public bool IsBackupFileMissing => !BackupFileExists;

    public BackupDiskState? DiskState { get; }

    public uint? CurrentDiskCrc32 { get; }

    public string? FormattedCurrentDiskCrc32 { get; }

    public string FormattedPreCleanCrc32 { get; }

    public string FormattedPostCleanCrc32 { get; }

    public string CrcTransitionDisplay { get; }

    public string FormattedFileSize { get; }

    public int ItmRemoved => Entry.ItmRemoved;

    public int UdrRepaired => Entry.UdrRepaired;

    public string ChangesSummary { get; }

    public DateTimeOffset? RestoredAtUtc { get; }

    public bool WasRestored { get; }

    public string? RestoredDisplayText { get; }

    public IReadOnlyList<string> CleanedMasterDependencies { get; }

    public bool HasCleanedMasterDependencies { get; }

    public string? MasterDependenciesSummary { get; }

    public ICommand RestoreCommand { get; }

    public string RestoreButtonAutomationName { get; }

    public string RestoreButtonTooltip { get; }
}
