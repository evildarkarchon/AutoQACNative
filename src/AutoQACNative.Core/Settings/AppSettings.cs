using System.Collections.ObjectModel;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Settings;

/// <summary>
/// User-selectable Avalonia visual theme mode persisted in settings.json.
/// </summary>
public enum AppThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

/// <summary>
/// Persisted top-level window placement bounds (never storing Minimized state).
/// </summary>
public sealed record WindowBoundsSettings(
    double X,
    double Y,
    double Width,
    double Height,
    bool IsMaximized = false);

/// <summary>
/// Persisted Split Workbench UI layout and appearance preferences.
/// </summary>
public sealed record UiPreferences
{
    public const double DefaultInspectorWidth = 360;
    public const double MinInspectorWidth = 280;
    public const double MaxInspectorWidth = 520;

    public const double DefaultLogDrawerHeight = 220;
    public const double MinLogDrawerHeight = 140;
    public const double MaxLogDrawerHeight = 480;

    public static UiPreferences Default { get; } = new();

    public AppThemeMode ThemeMode { get; init; } = AppThemeMode.System;
    public bool FollowSystemAccentColor { get; init; } = true;
    public bool UseMicaBackdrop { get; init; } = true;
    public WindowBoundsSettings? WindowBounds { get; init; }
    public double InspectorWidth { get; init; } = DefaultInspectorWidth;
    public bool InspectorExpanded { get; init; } = true;
    public double LogDrawerHeight { get; init; } = DefaultLogDrawerHeight;

    public UiPreferences Normalize()
    {
        var normalizedTheme = Enum.IsDefined(ThemeMode) ? ThemeMode : AppThemeMode.System;
        var normalizedInspectorWidth = ClampFinite(InspectorWidth, DefaultInspectorWidth, MinInspectorWidth, MaxInspectorWidth);
        var normalizedLogDrawerHeight = ClampFinite(LogDrawerHeight, DefaultLogDrawerHeight, MinLogDrawerHeight, MaxLogDrawerHeight);

        var normalizedBounds = WindowBounds is { } bounds
            && double.IsFinite(bounds.X)
            && double.IsFinite(bounds.Y)
            && double.IsFinite(bounds.Width)
            && double.IsFinite(bounds.Height)
            && bounds.Width > 0
            && bounds.Height > 0
                ? bounds
                : null;

        return this with
        {
            ThemeMode = normalizedTheme,
            WindowBounds = normalizedBounds,
            InspectorWidth = normalizedInspectorWidth,
            LogDrawerHeight = normalizedLogDrawerHeight
        };
    }

    private static double ClampFinite(double value, double fallback, double min, double max)
        => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

/// <summary>
/// Per-Target Game path and output configuration stored under settings.json games.&lt;TargetGame&gt;.
/// </summary>
public sealed record TargetGameSettings
{
    public static TargetGameSettings Default { get; } = new();

    public StoreEdition? SelectedInstallSource { get; init; }
    public string? CustomDataPath { get; init; }
    public string? CustomPluginsTxtPath { get; init; }
    public string? CustomLootUserlistPath { get; init; }
    public bool AlternateOutputEnabled { get; init; }
    public string? AlternateOutputDir { get; init; }
    public bool AlternateOutputZip { get; init; }

    public TargetGameSettings Normalize()
    {
        var normalizedEdition = SelectedInstallSource is { } edition && Enum.IsDefined(edition)
            ? edition
            : (StoreEdition?)null;

        return this with
        {
            SelectedInstallSource = normalizedEdition,
            CustomDataPath = NormalizeOptionalString(CustomDataPath),
            CustomPluginsTxtPath = NormalizeOptionalString(CustomPluginsTxtPath),
            CustomLootUserlistPath = NormalizeOptionalString(CustomLootUserlistPath),
            AlternateOutputDir = NormalizeOptionalString(AlternateOutputDir)
        };
    }

    internal static string? NormalizeOptionalString(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Immutable root settings document persisted atomically to &lt;AppConfigRoot&gt;\settings.json (schemaVersion: 1).
/// </summary>
public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 1;
    public const int DefaultBackupRetentionCount = 5;

    private static readonly IReadOnlyDictionary<TargetGame, TargetGameSettings> EmptyGames =
        new ReadOnlyDictionary<TargetGame, TargetGameSettings>(new Dictionary<TargetGame, TargetGameSettings>());

    public static AppSettings Default { get; } = new();

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public TargetGame LastSelectedGame { get; init; } = TargetGame.SkyrimSE;
    public bool StopOnFirstError { get; init; }
    public bool SkipLootVerifiedClean { get; init; }
    public bool LootAutoCheckOnLaunch { get; init; } = true;
    public bool EnableLootUserlist { get; init; } = true;
    public bool BackupEnabled { get; init; } = true;
    public int? BackupRetentionCount { get; init; } = DefaultBackupRetentionCount;
    public string? BackupRootOverride { get; init; }
    public bool VerboseDiagnosticLogging { get; init; }
    public bool CheckForAppUpdatesOnLaunch { get; init; } = true;
    public DateTimeOffset? LastAppUpdateCheckUtc { get; init; }
    public string? DismissedUpdateVersion { get; init; }

    // Optional advanced cache/spill overrides (null = automatic runtime defaults).
    public long? MasterCacheSoftCeilingBytes { get; init; }
    public int? MaxOpenMasterHandles { get; init; }
    public long? PassSpillThresholdBytes { get; init; }
    public long? DryRunTotalRamBudgetBytes { get; init; }

    public UiPreferences Ui { get; init; } = UiPreferences.Default;
    public IReadOnlyDictionary<TargetGame, TargetGameSettings> Games { get; init; } = EmptyGames;

    public TargetGameSettings GetGameSettings(TargetGame game)
        => Games.TryGetValue(game, out var settings) ? settings : TargetGameSettings.Default;

    public AppSettings WithGameSettings(TargetGame game, TargetGameSettings gameSettings)
    {
        ArgumentNullException.ThrowIfNull(gameSettings);

        var updated = new Dictionary<TargetGame, TargetGameSettings>(Games)
        {
            [game] = gameSettings.Normalize()
        };

        return this with
        {
            Games = new ReadOnlyDictionary<TargetGame, TargetGameSettings>(updated)
        };
    }

    public CleaningEngineOptions ToCleaningEngineOptions()
        => new()
        {
            MasterCacheSoftCeilingBytes = MasterCacheSoftCeilingBytes,
            MaxOpenMasterHandles = MaxOpenMasterHandles,
            PassSpillThresholdBytes = PassSpillThresholdBytes,
            DryRunTotalRamBudgetBytes = DryRunTotalRamBudgetBytes
        };

    public AppSettings Normalize()
    {
        var normalizedGames = EmptyGames;
        if (Games is { Count: > 0 })
        {
            var copy = new Dictionary<TargetGame, TargetGameSettings>(Games.Count);
            foreach (var (game, entry) in Games)
            {
                if (Enum.IsDefined(game) && entry is not null)
                {
                    copy[game] = entry.Normalize();
                }
            }

            if (copy.Count > 0)
            {
                normalizedGames = new ReadOnlyDictionary<TargetGame, TargetGameSettings>(copy);
            }
        }

        return this with
        {
            SchemaVersion = CurrentSchemaVersion,
            LastSelectedGame = Enum.IsDefined(LastSelectedGame) ? LastSelectedGame : TargetGame.SkyrimSE,
            BackupRetentionCount = BackupRetentionCount is { } count ? Math.Max(1, count) : null,
            BackupRootOverride = TargetGameSettings.NormalizeOptionalString(BackupRootOverride),
            DismissedUpdateVersion = TargetGameSettings.NormalizeOptionalString(DismissedUpdateVersion),
            MasterCacheSoftCeilingBytes = MasterCacheSoftCeilingBytes is > 0 ? MasterCacheSoftCeilingBytes : null,
            MaxOpenMasterHandles = MaxOpenMasterHandles is > 0 ? MaxOpenMasterHandles : null,
            PassSpillThresholdBytes = PassSpillThresholdBytes is > 0 ? PassSpillThresholdBytes : null,
            DryRunTotalRamBudgetBytes = DryRunTotalRamBudgetBytes is > 0 ? DryRunTotalRamBudgetBytes : null,
            Ui = (Ui ?? UiPreferences.Default).Normalize(),
            Games = normalizedGames
        };
    }
}
