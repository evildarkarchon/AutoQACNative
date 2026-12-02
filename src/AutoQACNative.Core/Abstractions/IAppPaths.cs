using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Identifies which precedence tier determined the active &lt;AppConfigRoot&gt;.
/// </summary>
public enum AppConfigRootSource
{
    CliArgument = 0,
    EnvironmentVariable = 1,
    PortableMarker = 2,
    LocalAppData = 3
}

/// <summary>
/// Unified application path contract resolving &lt;AppConfigRoot&gt;, bundled assets rooted
/// strictly at AppContext.BaseDirectory, and run-scoped temporary spill paths.
/// </summary>
public interface IAppPaths
{
    string AppBaseDirectory { get; }
    string AppConfigRoot { get; }
    AppConfigRootSource ConfigRootSource { get; }
    bool IsPortable { get; }

    string SettingsFilePath { get; }
    string SkipListFilePath { get; }
    string LogsDirectory { get; }
    string ReportsDirectory { get; }
    string BackupsDirectory { get; }
    string LootCacheDirectory { get; }
    string TempRunsRootDirectory { get; }

    string GetBundledAssetPath(string relativePath);
    string GetTargetGameReportsDirectory(TargetGame game);
    string GetTargetGameBackupsDirectory(TargetGame game);
    string GetRunSpillDirectory(int processId, string runId);
}
