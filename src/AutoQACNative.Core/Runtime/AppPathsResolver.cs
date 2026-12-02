using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Typed startup exception thrown when the resolved &lt;AppConfigRoot&gt; cannot be created or written to.
/// Never silently falls back to %LOCALAPPDATA% when an explicit root fails.
/// </summary>
public sealed class AppConfigRootNotWritableException : Exception
{
    public string ConfiguredPath { get; }
    public AppConfigRootSource SourceKind { get; }

    public AppConfigRootNotWritableException(
        string configuredPath,
        AppConfigRootSource sourceKind,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ConfiguredPath = configuredPath;
        SourceKind = sourceKind;
    }
}

/// <summary>
/// OS-boundary probe verifying that an &lt;AppConfigRoot&gt; directory can be created and written to.
/// </summary>
public interface IAppConfigRootWritabilityProbe
{
    void EnsureWritable(string directoryPath);
}

/// <summary>
/// Default filesystem writability probe creating and removing a short-lived probe file.
/// </summary>
public sealed class FileSystemConfigRootWritabilityProbe : IAppConfigRootWritabilityProbe
{
    public static FileSystemConfigRootWritabilityProbe Instance { get; } = new();

    public void EnsureWritable(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        if (File.Exists(directoryPath))
        {
            throw new IOException($"Configured path '{directoryPath}' is an existing file, not a directory.");
        }

        Directory.CreateDirectory(directoryPath);

        var probeFile = Path.Combine(directoryPath, $".autoqac-write-probe.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(
                probeFile,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.WriteThrough))
            {
                stream.WriteByte(0);
                stream.Flush(flushToDisk: true);
            }
        }
        finally
        {
            if (File.Exists(probeFile))
            {
                try
                {
                    File.Delete(probeFile);
                }
                catch (IOException)
                {
                    // Best-effort cleanup of probe file.
                }
                catch (UnauthorizedAccessException)
                {
                    // Best-effort cleanup of probe file.
                }
            }
        }
    }
}

/// <summary>
/// Inputs used to resolve &lt;AppConfigRoot&gt; and application paths deterministically.
/// </summary>
public sealed record AppPathResolutionOptions
{
    public string? AppBaseDirectory { get; init; }
    public string? CliConfigDir { get; init; }
    public string? EnvironmentConfigDir { get; init; }
    public string? LocalAppDataDirectory { get; init; }
    public string? TempDirectory { get; init; }

    public static AppPathResolutionOptions FromCurrentEnvironment(string? cliConfigDir = null)
        => new()
        {
            AppBaseDirectory = AppContext.BaseDirectory,
            CliConfigDir = cliConfigDir,
            EnvironmentConfigDir = Environment.GetEnvironmentVariable(AppPathsResolver.ConfigDirEnvironmentVariable),
            LocalAppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            TempDirectory = Path.GetTempPath()
        };
}

/// <summary>
/// Immutable implementation of <see cref="IAppPaths"/>.
/// </summary>
public sealed class AppPaths : IAppPaths
{
    private readonly string _appBaseDirectoryWithSeparator;

    internal AppPaths(
        string appBaseDirectory,
        string appConfigRoot,
        AppConfigRootSource configRootSource,
        string tempRunsRootDirectory)
    {
        AppBaseDirectory = appBaseDirectory;
        _appBaseDirectoryWithSeparator = PathNormalization.EnsureTrailingSeparator(appBaseDirectory);
        AppConfigRoot = appConfigRoot;
        ConfigRootSource = configRootSource;
        TempRunsRootDirectory = tempRunsRootDirectory;

        SettingsFilePath = Path.Combine(appConfigRoot, "settings.json");
        SkipListFilePath = Path.Combine(appConfigRoot, "skiplist.json");
        LogsDirectory = Path.Combine(appConfigRoot, "logs");
        ReportsDirectory = Path.Combine(appConfigRoot, "reports");
        BackupsDirectory = Path.Combine(appConfigRoot, "backups");
        LootCacheDirectory = Path.Combine(appConfigRoot, "loot");
    }

    public string AppBaseDirectory { get; }
    public string AppConfigRoot { get; }
    public AppConfigRootSource ConfigRootSource { get; }
    public bool IsPortable => ConfigRootSource == AppConfigRootSource.PortableMarker;

    public string SettingsFilePath { get; }
    public string SkipListFilePath { get; }
    public string LogsDirectory { get; }
    public string ReportsDirectory { get; }
    public string BackupsDirectory { get; }
    public string LootCacheDirectory { get; }
    public string TempRunsRootDirectory { get; }

    public string GetBundledAssetPath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        if (Path.IsPathRooted(relativePath)
            || relativePath.StartsWith('/')
            || relativePath.StartsWith('\\'))
        {
            throw new ArgumentException(
                $"Bundled asset path '{relativePath}' must be relative to AppBaseDirectory.",
                nameof(relativePath));
        }

        var normalizedRelative = relativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        var combined = Path.GetFullPath(Path.Combine(AppBaseDirectory, normalizedRelative));
        if (!combined.StartsWith(_appBaseDirectoryWithSeparator, PathNormalization.PathComparison))
        {
            throw new ArgumentException(
                $"Bundled asset path '{relativePath}' escapes AppBaseDirectory.",
                nameof(relativePath));
        }

        return combined;
    }

    public string GetTargetGameReportsDirectory(TargetGame game)
        => Path.Combine(ReportsDirectory, game.ToString());

    public string GetTargetGameBackupsDirectory(TargetGame game)
        => Path.Combine(BackupsDirectory, game.ToString());

    public string GetRunSpillDirectory(int processId, string runId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        return Path.Combine(TempRunsRootDirectory, $"{processId}_{runId}");
    }
}

/// <summary>
/// Resolves <see cref="IAppPaths"/> with strict &lt;AppConfigRoot&gt; precedence and fail-fast writability checks.
/// </summary>
public static class AppPathsResolver
{
    public const string ConfigDirEnvironmentVariable = "AUTOQAC_CONFIG_DIR";
    public const string ApplicationDirectoryName = "AutoQACNative";
    public const string PortableUserDataDirectoryName = "userdata";

    public static AppPaths Resolve(
        AppPathResolutionOptions? options = null,
        IAppConfigRootWritabilityProbe? writabilityProbe = null)
    {
        var effectiveOptions = options ?? AppPathResolutionOptions.FromCurrentEnvironment();
        var probe = writabilityProbe ?? FileSystemConfigRootWritabilityProbe.Instance;

        var rawAppBase = string.IsNullOrWhiteSpace(effectiveOptions.AppBaseDirectory)
            ? AppContext.BaseDirectory
            : effectiveOptions.AppBaseDirectory;
        var appBaseDirectory = PathNormalization.NormalizeDirectoryPath(rawAppBase);

        var rawTemp = string.IsNullOrWhiteSpace(effectiveOptions.TempDirectory)
            ? Path.GetTempPath()
            : effectiveOptions.TempDirectory;
        var tempRunsRoot = PathNormalization.NormalizeDirectoryPath(Path.Combine(rawTemp, ApplicationDirectoryName, "runs"));

        var (rawConfigRoot, sourceKind) = SelectConfigRoot(effectiveOptions, appBaseDirectory);
        string canonicalConfigRoot;
        try
        {
            canonicalConfigRoot = PathNormalization.NormalizeDirectoryPath(rawConfigRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw CreateNotWritableException(rawConfigRoot, sourceKind, ex);
        }

        try
        {
            probe.EnsureWritable(canonicalConfigRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or PathTooLongException)
        {
            throw CreateNotWritableException(canonicalConfigRoot, sourceKind, ex);
        }

        return new AppPaths(appBaseDirectory, canonicalConfigRoot, sourceKind, tempRunsRoot);
    }

    private static (string RawPath, AppConfigRootSource SourceKind) SelectConfigRoot(
        AppPathResolutionOptions options,
        string appBaseDirectory)
    {
        if (!string.IsNullOrWhiteSpace(options.CliConfigDir))
        {
            return (options.CliConfigDir.Trim(), AppConfigRootSource.CliArgument);
        }

        if (!string.IsNullOrWhiteSpace(options.EnvironmentConfigDir))
        {
            return (options.EnvironmentConfigDir.Trim(), AppConfigRootSource.EnvironmentVariable);
        }

        if (HasPortableMarker(appBaseDirectory))
        {
            return (Path.Combine(appBaseDirectory, PortableUserDataDirectoryName), AppConfigRootSource.PortableMarker);
        }

        var localAppData = string.IsNullOrWhiteSpace(options.LocalAppDataDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : options.LocalAppDataDirectory;

        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new AppConfigRootNotWritableException(
                string.Empty,
                AppConfigRootSource.LocalAppData,
                "Could not resolve %LOCALAPPDATA% for AutoQACNative configuration storage. Specify --config-dir or AUTOQAC_CONFIG_DIR.");
        }

        return (Path.Combine(localAppData, ApplicationDirectoryName), AppConfigRootSource.LocalAppData);
    }

    private static bool HasPortableMarker(string appBaseDirectory)
        => File.Exists(Path.Combine(appBaseDirectory, "portable"))
            || File.Exists(Path.Combine(appBaseDirectory, "portable.txt"));

    private static AppConfigRootNotWritableException CreateNotWritableException(
        string configuredPath,
        AppConfigRootSource sourceKind,
        Exception innerException)
    {
        var sourceLabel = sourceKind switch
        {
            AppConfigRootSource.CliArgument => "--config-dir",
            AppConfigRootSource.EnvironmentVariable => ConfigDirEnvironmentVariable,
            AppConfigRootSource.PortableMarker => "portable marker next to AutoQACNative",
            AppConfigRootSource.LocalAppData => "default LocalAppData directory",
            _ => sourceKind.ToString()
        };

        var message = $"The AutoQACNative configuration directory '{configuredPath}' (from {sourceLabel}) is not writable. "
            + "Move AutoQACNative out of a protected folder (such as Program Files) or choose a writable --config-dir path.";

        return new AppConfigRootNotWritableException(configuredPath, sourceKind, message, innerException);
    }
}
