using System.Diagnostics;
using System.Text;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Process invocation parameters passed to <see cref="IProcessLauncher"/>.
/// </summary>
public sealed record ProcessLaunchRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    TimeSpan Timeout);

/// <summary>
/// Raw process execution result returned by <see cref="IProcessLauncher"/>.
/// </summary>
public sealed record ProcessLaunchResult(
    int ExitCode,
    bool TimedOut,
    TimeSpan Elapsed,
    string StandardOutput,
    string StandardError);

/// <summary>
/// Injectable process execution abstraction allowing self-tests to verify CLI arguments,
/// isolation, sequential locking, timeouts, and cleanup without a real xEdit binary.
/// </summary>
public interface IProcessLauncher
{
    Task<ProcessLaunchResult> LaunchAsync(
        ProcessLaunchRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Production <see cref="IProcessLauncher"/> backed by <see cref="Process"/> with bounded timeout
/// and full process-tree termination on timeout or cancellation.
/// </summary>
public sealed class SystemProcessLauncher : IProcessLauncher
{
    public static SystemProcessLauncher Instance { get; } = new();

    public async Task<ProcessLaunchResult> LaunchAsync(
        ProcessLaunchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileName);
        if (request.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Process timeout must be positive.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        var stopwatch = Stopwatch.StartNew();

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process '{request.FileName}'.");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(request.Timeout);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
            TryKillProcessTree(process);
        }
        catch (OperationCanceledException)
        {
            TryKillProcessTree(process);
            throw;
        }

        stopwatch.Stop();

        var stdout = await ReadStreamBestEffortAsync(stdoutTask).ConfigureAwait(false);
        var stderr = await ReadStreamBestEffortAsync(stderrTask).ConfigureAwait(false);

        return new ProcessLaunchResult(
            ExitCode: timedOut ? -1 : process.ExitCode,
            TimedOut: timedOut,
            Elapsed: stopwatch.Elapsed,
            StandardOutput: stdout,
            StandardError: stderr);
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch
        {
            // Best-effort process tree termination.
        }
    }

    private static async Task<string> ReadStreamBestEffortAsync(Task<string> streamTask)
    {
        try
        {
            var completed = await Task.WhenAny(streamTask, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
            return completed == streamTask ? await streamTask.ConfigureAwait(false) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// Parameters for a single isolated xEdit Quick Auto Clean invocation.
/// </summary>
public sealed record XEditRunRequest
{
    public required TargetGame TargetGame { get; init; }
    public required string StagedExecutablePath { get; init; }
    public required string DataDirectory { get; init; }
    public required string PluginsTxtPath { get; init; }
    public required string TargetPluginFileName { get; init; }
    public TimeSpan? Timeout { get; init; }
    public string? ArchiveIniOverride { get; init; }
    public bool RetainTempDirectories { get; init; }
    public string? TempRootDirectory { get; init; }
}

/// <summary>
/// Result of a single isolated xEdit Quick Auto Clean invocation.
/// </summary>
public sealed record XEditRunResult
{
    public required TargetGame TargetGame { get; init; }
    public required string TargetPluginFileName { get; init; }
    public required string StagedPluginOutputPath { get; init; }
    public required int ExitCode { get; init; }
    public required bool TimedOut { get; init; }
    public required TimeSpan Elapsed { get; init; }
    public required string RawLogText { get; init; }
    public required string LogFilePath { get; init; }
    public required string StandardOutput { get; init; }
    public required string StandardError { get; init; }
    public required IReadOnlyList<string> CommandLineArguments { get; init; }
    public required string GameIniContent { get; init; }
    public required string RunTempDirectory { get; init; }
    public required bool TempDirectoryCleanedUp { get; init; }

    public bool Succeeded => !TimedOut && ExitCode == 0;
}

/// <summary>
/// Executes xEdit 4.1.5s in headless Quick Auto Clean mode with full directory/INI/log isolation,
/// sequential execution gating via <see cref="SemaphoreSlim"/>, bounded timeouts, and automatic
/// temp directory cleanup on passing runs.
/// </summary>
public sealed class XEditProcessRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Process-wide sequential gate used by default for real xEdit executions so concurrent
    /// xEdit instances never race against shared staging or OS locks.
    /// </summary>
    public static SemaphoreSlim SharedExecutionGate { get; } = new(1, 1);

    private readonly IProcessLauncher _processLauncher;
    private readonly TimeSpan _defaultTimeout;
    private readonly SemaphoreSlim _executionGate;

    public XEditProcessRunner(
        IProcessLauncher? processLauncher = null,
        TimeSpan? defaultTimeout = null,
        SemaphoreSlim? executionGate = null)
    {
        _processLauncher = processLauncher ?? SystemProcessLauncher.Instance;
        _defaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(ParityConfig.DefaultPerPluginTimeoutSeconds);
        if (_defaultTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(defaultTimeout), "Default timeout must be positive.");
        }

        // Default to process-wide gate for real process launches; use a dedicated per-runner gate
        // for injected mock launchers unless caller passes a shared gate explicitly.
        _executionGate = executionGate ?? (processLauncher is null ? SharedExecutionGate : new SemaphoreSlim(1, 1));
    }

    public static string GetTargetGameFlag(TargetGame game) => game switch
    {
        TargetGame.SkyrimSE => "-sse",
        TargetGame.Fallout4 => "-fo4",
        _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
    };

    /// <summary>
    /// Builds the exact verified TES5Edit 4.1.5s QAC CLI argument list, including all isolation flags
    /// and the mandatory positional target plugin filename at the end.
    /// </summary>
    public static IReadOnlyList<string> BuildCommandLineArguments(
        TargetGame game,
        string dataDir,
        string myGamesDir,
        string gameIniPath,
        string customIniPath,
        string pluginsTxtPath,
        string backupDir,
        string scriptsDir,
        string tempDir,
        string logFilePath,
        string targetPluginFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(myGamesDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameIniPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(customIniPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginsTxtPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptsDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(tempDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(logFilePath);
        ValidatePluginFileName(targetPluginFileName);

        return
        [
            GetTargetGameFlag(game),
            $"-D:{dataDir}",
            $"-M:{myGamesDir}",
            $"-I:{gameIniPath}",
            $"-CustomIni:{customIniPath}",
            $"-P:{pluginsTxtPath}",
            $"-B:{backupDir}",
            $"-S:{scriptsDir}",
            $"-T:{tempDir}",
            $"-R:{logFilePath}",
            "-DontCache",
            "-quickautoclean",
            "-autoload",
            "-autoexit",
            targetPluginFileName
        ];
    }

    /// <summary>
    /// Generates a clean isolated <c>-I:</c> game INI declaring <c>[Archive]</c>
    /// <c>sResourceArchiveList</c> / <c>sResourceArchiveList2</c> entries for any BSA/BA2 archives
    /// staged inside <paramref name="dataDirectory"/>.
    /// </summary>
    public static string BuildGameIniContent(TargetGame game, string dataDirectory)
    {
        var archiveExtension = game switch
        {
            TargetGame.SkyrimSE => ".bsa",
            TargetGame.Fallout4 => ".ba2",
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
        };

        var primaryArchives = new List<string>();
        var secondaryArchives = new List<string>();

        if (Directory.Exists(dataDirectory))
        {
            var allArchives = Directory.EnumerateFiles(dataDirectory, $"*{archiveExtension}", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName)
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .Select(static name => name!)
                .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var archive in allArchives)
            {
                if (IsPrimaryResourceArchive(archive))
                {
                    primaryArchives.Add(archive);
                }
                else
                {
                    secondaryArchives.Add(archive);
                }
            }

            if (primaryArchives.Count == 0 && secondaryArchives.Count > 0)
            {
                primaryArchives.AddRange(secondaryArchives);
                secondaryArchives.Clear();
            }
        }

        var language = game switch
        {
            TargetGame.SkyrimSE => "ENGLISH",
            TargetGame.Fallout4 => "en",
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
        };

        var sb = new StringBuilder();
        sb.AppendLine("[General]");
        sb.Append("sLanguage=").AppendLine(language);
        sb.AppendLine();
        sb.AppendLine("[Archive]");
        sb.AppendLine("bInvalidateOlderFiles=1");
        sb.Append("sResourceArchiveList=").AppendLine(string.Join(", ", primaryArchives));
        sb.Append("sResourceArchiveList2=").AppendLine(string.Join(", ", secondaryArchives));
        return sb.ToString();
    }

    /// <summary>
    /// Builds a minimal, clean xEdit <c>.sseviewsettings</c>/<c>.fo4viewsettings</c> INI that
    /// suppresses interactive first-run modal dialogs (such as <c>TfrmDeveloperMessage</c>,
    /// <c>WhatsNew</c>, and <c>ShowTip</c>) and background GitHub/NexusMods update checks
    /// without altering any cleaning or record-processing defaults.
    /// </summary>
    public static string BuildHeadlessViewSettingsContent(DateTime? utcNow = null)
    {
        // Delphi TDateTime day count since 1899-12-30 (matches Trunc(Date) in xeMainForm.ShowDeveloperMessage).
        var today = (utcNow ?? DateTime.UtcNow).Date;
        var delphiDate = (int)(today - new DateTime(1899, 12, 30)).TotalDays;

        var sb = new StringBuilder();
        sb.AppendLine("[Init]");
        sb.AppendLine("FirstStart=1");
        sb.AppendLine();
        sb.AppendLine("[DeveloperMessage]");
        sb.AppendLine("Version=99999999");
        sb.Append("LastShownOn=").AppendLine(delphiDate.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.AppendLine();
        sb.AppendLine("[WhatsNew]");
        sb.AppendLine("Version=99999999");
        sb.AppendLine();
        sb.AppendLine("[Options]");
        sb.AppendLine("Patron=1");
        sb.AppendLine("ShowTip=0");
        sb.AppendLine("NoGitHubCheck=1");
        sb.AppendLine("NoNexusModsCheck=1");
        return sb.ToString();
    }

    public static string GetViewSettingsFilePath(TargetGame game, string pluginsTxtPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginsTxtPath);
        var ext = game switch
        {
            TargetGame.SkyrimSE => ".sseviewsettings",
            TargetGame.Fallout4 => ".fo4viewsettings",
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Unsupported target game.")
        };

        return Path.ChangeExtension(Path.GetFullPath(pluginsTxtPath), ext);
    }

    public async Task<XEditRunResult> RunAsync(
        XEditRunRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.StagedExecutablePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PluginsTxtPath);
        ValidatePluginFileName(request.TargetPluginFileName);

        var timeout = request.Timeout ?? _defaultTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Run timeout must be positive.");
        }

        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? runTempDir = null;
        string? createdViewSettingsPath = null;
        try
        {
            var tempRoot = string.IsNullOrWhiteSpace(request.TempRootDirectory)
                ? Path.GetTempPath()
                : Path.GetFullPath(request.TempRootDirectory);

            var runId = Guid.NewGuid().ToString("N");
            runTempDir = Path.Combine(tempRoot, $"AutoQACNative_XEditRun_{runId}");

            var myGamesDir = Path.Combine(runTempDir, "myGames");
            var backupDir = Path.Combine(runTempDir, "backup");
            var scriptsDir = Path.Combine(runTempDir, "scripts");
            var tempDir = Path.Combine(runTempDir, "temp");
            var logsDir = Path.Combine(runTempDir, "logs");

            Directory.CreateDirectory(myGamesDir);
            Directory.CreateDirectory(backupDir);
            Directory.CreateDirectory(scriptsDir);
            Directory.CreateDirectory(tempDir);
            Directory.CreateDirectory(logsDir);

            var iniPrefix = request.TargetGame == TargetGame.SkyrimSE ? "Skyrim" : "Fallout4";
            var gameIniPath = Path.Combine(myGamesDir, $"{iniPrefix}.ini");
            var customIniPath = Path.Combine(myGamesDir, $"{iniPrefix}Custom.ini");
            var logFilePath = Path.Combine(logsDir, $"xedit_{runId}.log");

            var gameIniContent = request.ArchiveIniOverride
                ?? BuildGameIniContent(request.TargetGame, request.DataDirectory);

            await File.WriteAllTextAsync(gameIniPath, gameIniContent, Utf8NoBom, cancellationToken)
                .ConfigureAwait(false);
            await File.WriteAllTextAsync(customIniPath, string.Empty, Utf8NoBom, cancellationToken)
                .ConfigureAwait(false);

            var fullPluginsTxtPath = Path.GetFullPath(request.PluginsTxtPath);
            var viewSettingsPath = GetViewSettingsFilePath(request.TargetGame, fullPluginsTxtPath);
            var viewSettingsDir = Path.GetDirectoryName(viewSettingsPath);
            if (!string.IsNullOrWhiteSpace(viewSettingsDir) && Directory.Exists(viewSettingsDir))
            {
                // Seed clean headless view settings so xEdit 4.1.5s never blocks on modal first-run
                // dialogs (TfrmDeveloperMessage / WhatsNew / ShowTip) when running in an isolated dir.
                var existedBefore = File.Exists(viewSettingsPath);
                await File.WriteAllTextAsync(
                    viewSettingsPath,
                    BuildHeadlessViewSettingsContent(),
                    Utf8NoBom,
                    cancellationToken).ConfigureAwait(false);
                if (!existedBefore)
                {
                    createdViewSettingsPath = viewSettingsPath;
                }
            }

            var args = BuildCommandLineArguments(
                game: request.TargetGame,
                dataDir: Path.GetFullPath(request.DataDirectory),
                myGamesDir: myGamesDir,
                gameIniPath: gameIniPath,
                customIniPath: customIniPath,
                pluginsTxtPath: fullPluginsTxtPath,
                backupDir: backupDir,
                scriptsDir: scriptsDir,
                tempDir: tempDir,
                logFilePath: logFilePath,
                targetPluginFileName: request.TargetPluginFileName);

            var workingDirectory = Path.GetDirectoryName(Path.GetFullPath(request.StagedExecutablePath))
                ?? runTempDir;

            var launchResult = await _processLauncher.LaunchAsync(
                new ProcessLaunchRequest(
                    FileName: Path.GetFullPath(request.StagedExecutablePath),
                    Arguments: args,
                    WorkingDirectory: workingDirectory,
                    Timeout: timeout),
                cancellationToken).ConfigureAwait(false);

            var rawLogText = await ReadLogFileBestEffortAsync(logFilePath).ConfigureAwait(false);

            var shouldCleanup = !launchResult.TimedOut
                && launchResult.ExitCode == 0
                && !request.RetainTempDirectories;

            var cleanedUp = false;
            if (shouldCleanup)
            {
                StagingFileOps.TryDeleteDirectory(runTempDir);
                cleanedUp = !Directory.Exists(runTempDir);
                if (createdViewSettingsPath is not null)
                {
                    StagingFileOps.TryDeleteFile(createdViewSettingsPath);
                }
            }

            return new XEditRunResult
            {
                TargetGame = request.TargetGame,
                TargetPluginFileName = request.TargetPluginFileName,
                StagedPluginOutputPath = Path.Combine(Path.GetFullPath(request.DataDirectory), request.TargetPluginFileName),
                ExitCode = launchResult.ExitCode,
                TimedOut = launchResult.TimedOut,
                Elapsed = launchResult.Elapsed,
                RawLogText = rawLogText,
                LogFilePath = logFilePath,
                StandardOutput = launchResult.StandardOutput,
                StandardError = launchResult.StandardError,
                CommandLineArguments = args,
                GameIniContent = gameIniContent,
                RunTempDirectory = runTempDir,
                TempDirectoryCleanedUp = cleanedUp
            };
        }
        catch
        {
            if (runTempDir is not null && !request.RetainTempDirectories)
            {
                StagingFileOps.TryDeleteDirectory(runTempDir);
            }

            if (createdViewSettingsPath is not null && !request.RetainTempDirectories)
            {
                StagingFileOps.TryDeleteFile(createdViewSettingsPath);
            }

            throw;
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private static bool IsPrimaryResourceArchive(string fileName)
        => fileName.Contains("Interface", StringComparison.OrdinalIgnoreCase)
            || fileName.Contains("Misc", StringComparison.OrdinalIgnoreCase);

    private static void ValidatePluginFileName(string targetPluginFileName)
    {
        if (string.IsNullOrWhiteSpace(targetPluginFileName))
        {
            throw new ArgumentException("Target plugin filename must not be empty.", nameof(targetPluginFileName));
        }

        if (targetPluginFileName.IndexOfAny(['\\', '/', ':']) >= 0)
        {
            throw new ArgumentException(
                $"Target plugin argument must be a bare filename (e.g. 'DirtyMod.esp'), not a path: '{targetPluginFileName}'.",
                nameof(targetPluginFileName));
        }
    }

    private static async Task<string> ReadLogFileBestEffortAsync(string logFilePath)
    {
        if (!File.Exists(logFilePath))
        {
            return string.Empty;
        }

        try
        {
            return await File.ReadAllTextAsync(logFilePath, Encoding.UTF8).ConfigureAwait(false);
        }
        catch
        {
            return string.Empty;
        }
    }
}
