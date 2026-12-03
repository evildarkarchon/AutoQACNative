using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Patching;
using AutoQACNative.Core.Reporting;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Diagnostics;

/// <summary>
/// Previews and atomically creates shareable Diagnostic Bundle archives containing redacted logs,
/// config/quarantine files, generated diagnostics.json metadata, and the latest Cleaning Report,
/// while strictly excluding Plugin binaries, localized string tables, and Backups.
/// </summary>
public sealed class DiagnosticBundleService : IDiagnosticBundleService
{
    public const int MaxLogFiles = 4;
    public const int MaxLatestReportUncompressedBytes = 5 * 1024 * 1024;
    public const long TargetMaxArchiveBytes = 10L * 1024 * 1024;

    private const string DefaultLatestReportFileName = "latest-report.json";
    private const string SettingsCorruptPrefix = "settings.json.corrupt.";
    private const string SkipListCorruptPrefix = "skiplist.json.corrupt.";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions DiagnosticsJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly HashSet<string> ForbiddenExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".esm",
        ".esp",
        ".esl",
        ".strings",
        ".dlstrings",
        ".ilstrings"
    };

    private static readonly IReadOnlyList<string> DefaultExcludedCategories =
    [
        "Plugin binaries (.esm, .esp, .esl)",
        "Localized string tables (.STRINGS, .DLSTRINGS, .ILSTRINGS)",
        "Backup files and Backup directories"
    ];

    private readonly IAppPaths _paths;
    private readonly IPrivacyRedactor _privacyRedactor;
    private readonly ISettingsService? _settingsService;
    private readonly IGameDiscoveryService? _gameDiscoveryService;
    private readonly ILootMetadataService? _lootMetadataService;
    private readonly IBackupService? _backupService;
    private readonly IDiagnosticLatestReportProvider? _latestReportProvider;
    private readonly IJsonReportFormatter _jsonReportFormatter;
    private readonly CleaningEngineOptions? _defaultEngineOptions;
    private readonly IAtomicFileMover _atomicFileMover;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DiagnosticBundleService> _logger;

    public DiagnosticBundleService(
        IAppPaths paths,
        IPrivacyRedactor? privacyRedactor = null,
        ISettingsService? settingsService = null,
        IGameDiscoveryService? gameDiscoveryService = null,
        ILootMetadataService? lootMetadataService = null,
        IBackupService? backupService = null,
        IDiagnosticLatestReportProvider? latestReportProvider = null,
        CleaningEngineOptions? defaultEngineOptions = null,
        IAtomicFileMover? atomicFileMover = null,
        TimeProvider? timeProvider = null,
        ILogger<DiagnosticBundleService>? logger = null,
        IJsonReportFormatter? jsonReportFormatter = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _privacyRedactor = privacyRedactor ?? new PrivacyRedactor();
        _settingsService = settingsService;
        _gameDiscoveryService = gameDiscoveryService;
        _lootMetadataService = lootMetadataService;
        _backupService = backupService;
        _latestReportProvider = latestReportProvider;
        _jsonReportFormatter = jsonReportFormatter ?? new JsonReportFormatter();
        _defaultEngineOptions = defaultEngineOptions;
        _atomicFileMover = atomicFileMover ?? SystemAtomicFileMover.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<DiagnosticBundleService>.Instance;
    }

    public string GetDefaultArchiveFileName(DateTimeOffset? timestampUtc = null)
    {
        var effectiveUtc = (timestampUtc ?? _timeProvider.GetUtcNow()).ToUniversalTime();
        var stamp = effectiveUtc.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        return $"AutoQACNative_Diagnostics_{stamp}.zip";
    }

    public async Task<DiagnosticBundlePreview> PreviewBundleAsync(
        DiagnosticBundleRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);

        var excludedRoots = ResolveExcludedBackupRoots();
        var entries = new List<DiagnosticBundleEntryPreview>
        {
            new(
                ArchivePath: "diagnostics.json",
                Kind: DiagnosticBundleEntryKind.Metadata,
                Description: "App/runtime/Mutagen versions, active Target Game, environment badge, LOOT source, engine limits, and Backup manifest summaries (no binaries).",
                EstimatedBytes: null,
                IsRedacted: request.RedactPaths)
        };

        foreach (var logFile in DiscoverLogFiles(excludedRoots))
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(new DiagnosticBundleEntryPreview(
                ArchivePath: logFile.ArchivePath,
                Kind: DiagnosticBundleEntryKind.Log,
                Description: "Recent application log file.",
                EstimatedBytes: TryGetFileLength(logFile.SourcePath),
                IsRedacted: request.RedactPaths));
        }

        foreach (var configFile in DiscoverConfigFiles(excludedRoots))
        {
            cancellationToken.ThrowIfCancellationRequested();
            entries.Add(new DiagnosticBundleEntryPreview(
                ArchivePath: configFile.ArchivePath,
                Kind: configFile.Kind,
                Description: configFile.Kind == DiagnosticBundleEntryKind.QuarantinedConfig
                    ? "Quarantined corrupt configuration file."
                    : "Application configuration file.",
                EstimatedBytes: TryGetFileLength(configFile.SourcePath),
                IsRedacted: request.RedactPaths));
        }

        var latestReportIncluded = false;
        var latestReportTruncated = false;
        var latestReport = await TryLoadLatestReportAsync(request.TargetGame, warnings: null, cancellationToken)
            .ConfigureAwait(false);
        if (latestReport is not null)
        {
            var reportArchivePath = BuildSafeReportArchivePath(latestReport.FileName, excludedRoots);
            if (reportArchivePath is not null)
            {
                var (reportBytes, reportTruncated) = PrepareLatestReportPayload(
                    latestReport,
                    request.RedactPaths,
                    warnings: null);
                latestReportIncluded = true;
                latestReportTruncated = reportTruncated;
                entries.Add(new DiagnosticBundleEntryPreview(
                    ArchivePath: reportArchivePath,
                    Kind: DiagnosticBundleEntryKind.LatestReport,
                    Description: reportTruncated
                        ? "Latest Cleaning Report JSON for the active Target Game (records truncated to fit 5 MiB cap)."
                        : "Latest Cleaning Report JSON for the active Target Game.",
                    EstimatedBytes: reportBytes.LongLength,
                    IsRedacted: request.RedactPaths));
            }
        }

        return new DiagnosticBundlePreview(
            TargetGame: request.TargetGame,
            SuggestedArchiveFileName: GetDefaultArchiveFileName(),
            RedactPaths: request.RedactPaths,
            Entries: entries,
            PrivacyNotes: BuildPrivacyNotes(request.RedactPaths),
            ExcludedCategories: DefaultExcludedCategories,
            ExcludesPluginBinariesAndBackups: true,
            LatestReportIncluded: latestReportIncluded,
            LatestReportTruncated: latestReportTruncated);
    }

    public async Task<DiagnosticBundleResult> CreateBundleAsync(
        DiagnosticBundleRequest request,
        string outputArchivePath,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputArchivePath);

        var fullOutputPath = Path.GetFullPath(outputArchivePath.Trim());
        var outputDirectory = Path.GetDirectoryName(fullOutputPath)
            ?? throw new InvalidOperationException($"Output archive path '{fullOutputPath}' has no parent directory.");
        var archiveFileName = Path.GetFileName(fullOutputPath);
        if (string.IsNullOrWhiteSpace(archiveFileName))
        {
            throw new ArgumentException("Output archive path must include a filename.", nameof(outputArchivePath));
        }

        if (AtomicFileWriter.IsFileReadOnly(fullOutputPath))
        {
            throw new UnauthorizedAccessException(
                $"Target Diagnostic Bundle '{fullOutputPath}' is marked ReadOnly. Clear the ReadOnly attribute before exporting.");
        }

        var excludedRoots = ResolveExcludedBackupRoots();
        var warnings = new List<string>();
        var entriesToWrite = new List<PendingArchiveEntry>();

        // 1. Logs (up to 4 most recent .log files, opened with ReadWrite|Delete sharing for live Serilog files)
        foreach (var logFile in DiscoverLogFiles(excludedRoots))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var content = await TryReadSharedUtf8TextAsync(logFile.SourcePath, warnings, cancellationToken)
                .ConfigureAwait(false);
            if (content is not null)
            {
                var payload = _privacyRedactor.Redact(content, request.RedactPaths);
                entriesToWrite.Add(new PendingArchiveEntry(
                    logFile.ArchivePath,
                    logFile.Kind,
                    Utf8NoBom.GetBytes(payload),
                    request.RedactPaths));
            }
        }

        // 2. Config + quarantine files
        foreach (var configFile in DiscoverConfigFiles(excludedRoots))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var content = await TryReadSharedUtf8TextAsync(configFile.SourcePath, warnings, cancellationToken)
                .ConfigureAwait(false);
            if (content is not null)
            {
                var payload = _privacyRedactor.Redact(content, request.RedactPaths);
                entriesToWrite.Add(new PendingArchiveEntry(
                    configFile.ArchivePath,
                    configFile.Kind,
                    Utf8NoBom.GetBytes(payload),
                    request.RedactPaths));
            }
        }

        // 3. Latest Cleaning Report JSON (capped at 5 MiB via IDiagnosticLatestReportProvider)
        string? latestReportArchivePath = null;
        var latestReportTruncated = false;
        var latestReport = await TryLoadLatestReportAsync(request.TargetGame, warnings, cancellationToken)
            .ConfigureAwait(false);
        if (latestReport is not null)
        {
            latestReportArchivePath = BuildSafeReportArchivePath(latestReport.FileName, excludedRoots);
            if (latestReportArchivePath is not null)
            {
                var (redactedReportBytes, reportTruncated) = PrepareLatestReportPayload(
                    latestReport,
                    request.RedactPaths,
                    warnings);
                latestReportTruncated = reportTruncated;
                entriesToWrite.Add(new PendingArchiveEntry(
                    latestReportArchivePath,
                    DiagnosticBundleEntryKind.LatestReport,
                    redactedReportBytes,
                    request.RedactPaths));
            }
        }

        // 4. Generated diagnostics.json
        var diagnosticsJson = await BuildDiagnosticsJsonAsync(
                request,
                latestReportArchivePath,
                latestReportTruncated,
                warnings,
                cancellationToken)
            .ConfigureAwait(false);
        entriesToWrite.Insert(0, new PendingArchiveEntry(
            "diagnostics.json",
            DiagnosticBundleEntryKind.Metadata,
            Utf8NoBom.GetBytes(diagnosticsJson),
            request.RedactPaths));

        // Atomic write via same-directory temp archive + MoveOverwrite
        Directory.CreateDirectory(outputDirectory);
        var tempArchivePath = AtomicFileWriter.BuildPluginTempFilePath(outputDirectory, archiveFileName, "tmp");
        var committed = false;

        try
        {
            await AtomicFileWriter.WriteStreamDurableAsync(
                tempArchivePath,
                async (zipStream, ct) =>
                {
                    using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true);
                    foreach (var pending in entriesToWrite)
                    {
                        ct.ThrowIfCancellationRequested();

                        if (IsPathExcluded(sourceFilePath: null, pending.ArchivePath, excludedRoots))
                        {
                            continue;
                        }

                        var zipEntry = archive.CreateEntry(pending.ArchivePath, CompressionLevel.Optimal);
                        await using var entryStream = zipEntry.Open();
                        await entryStream.WriteAsync(pending.Utf8Bytes, ct).ConfigureAwait(false);
                    }
                },
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            _atomicFileMover.MoveOverwrite(tempArchivePath, fullOutputPath);
            committed = true;

            var archiveSizeBytes = new FileInfo(fullOutputPath).Length;
            var exceedsLimit = archiveSizeBytes > TargetMaxArchiveBytes;
            if (exceedsLimit)
            {
                warnings.Add(
                    $"Diagnostic Bundle size ({archiveSizeBytes:N0} bytes) exceeded the {TargetMaxArchiveBytes:N0}-byte (10 MiB) target.");
            }

            long totalUncompressedBytes = 0;
            var writtenSummaries = new List<DiagnosticBundleEntrySummary>(entriesToWrite.Count);
            foreach (var pending in entriesToWrite)
            {
                if (IsPathExcluded(sourceFilePath: null, pending.ArchivePath, excludedRoots))
                {
                    continue;
                }

                totalUncompressedBytes += pending.Utf8Bytes.Length;
                writtenSummaries.Add(new DiagnosticBundleEntrySummary(
                    pending.ArchivePath,
                    pending.Kind,
                    pending.Utf8Bytes.Length,
                    pending.IsRedacted));
            }

            return new DiagnosticBundleResult(
                ArchiveFilePath: fullOutputPath,
                ArchiveSizeBytes: archiveSizeBytes,
                TotalUncompressedBytes: totalUncompressedBytes,
                RedactPaths: request.RedactPaths,
                ExceedsTargetSizeLimit: exceedsLimit,
                Entries: writtenSummaries,
                Warnings: warnings);
        }
        finally
        {
            if (!committed)
            {
                AtomicFileWriter.TryDeleteFile(tempArchivePath);
            }
        }
    }

    private async Task<string> BuildDiagnosticsJsonAsync(
        DiagnosticBundleRequest request,
        string? latestReportArchivePath,
        bool latestReportTruncated,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var currentSettings = _settingsService?.Current ?? AppSettings.Default;
        var gameSettings = currentSettings.GetGameSettings(request.TargetGame);

        var (appVersion, appCommit) = ResolveAppVersionAndCommit(request);
        var resolvedEnvironment = ResolveGameEnvironment(request, gameSettings, warnings);
        var lootSnapshot = await ResolveLootSnapshotAsync(request, gameSettings, currentSettings, resolvedEnvironment, warnings, cancellationToken)
            .ConfigureAwait(false);
        var engineOptions = ResolveEngineOptions(request, currentSettings);
        var backupSummary = await ResolveBackupSummaryAsync(
                request.TargetGame,
                currentSettings.BackupRootOverride,
                warnings,
                cancellationToken)
            .ConfigureAwait(false);

        var document = new DiagnosticsDocument
        {
            SchemaVersion = 1,
            GeneratedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime(),
            TargetGame = request.TargetGame,
            RedactPaths = request.RedactPaths,
            Application = new DiagnosticsApplicationInfo(
                Version: appVersion,
                Commit: appCommit,
                ConfigRootSource: _paths.ConfigRootSource,
                IsPortable: _paths.IsPortable),
            Runtime = new DiagnosticsRuntimeInfo(
                OsDescription: RuntimeInformation.OSDescription,
                OsArchitecture: RuntimeInformation.OSArchitecture.ToString(),
                ProcessArchitecture: RuntimeInformation.ProcessArchitecture.ToString(),
                DotnetVersion: RuntimeInformation.FrameworkDescription,
                ClrVersion: Environment.Version.ToString(),
                MutagenVersion: ResolveMutagenVersion()),
            Environment = resolvedEnvironment is null
                ? null
                : new DiagnosticsEnvironmentInfo(
                    Kind: resolvedEnvironment.RuntimeEnvironment.Kind,
                    Badge: resolvedEnvironment.RuntimeEnvironment.DisplayLabel,
                    ActiveDataDirectory: resolvedEnvironment.ActiveDataDirectory,
                    ActivePluginsTxtPath: resolvedEnvironment.ActivePluginsTxtPath,
                    IsManualDataOverride: resolvedEnvironment.IsManualDataOverride,
                    IsUnsafeInstallLocation: resolvedEnvironment.IsUnsafeInstallLocation,
                    LoadedUsvfsModule: resolvedEnvironment.RuntimeEnvironment.LoadedUsvfsModule,
                    VortexDeploymentMarkerPath: resolvedEnvironment.RuntimeEnvironment.VortexDeploymentMarkerPath),
            Loot = lootSnapshot is null
                ? null
                : new DiagnosticsLootInfo(
                    Masterlist: new DiagnosticsLootMasterlistInfo(
                        Kind: lootSnapshot.MasterlistSource.Kind,
                        RepositoryName: lootSnapshot.MasterlistSource.RepositoryName,
                        Branch: lootSnapshot.MasterlistSource.Branch,
                        FilePath: lootSnapshot.MasterlistSource.FilePath,
                        ETag: lootSnapshot.MasterlistSource.ETag,
                        BundledCommitSha: lootSnapshot.MasterlistSource.BundledCommitSha,
                        LastCheckedUtc: lootSnapshot.MasterlistSource.LastCheckedUtc,
                        LastUpdatedUtc: lootSnapshot.MasterlistSource.LastUpdatedUtc),
                    Userlist: new DiagnosticsLootUserlistInfo(
                        Kind: lootSnapshot.UserlistSource.Kind,
                        FilePath: lootSnapshot.UserlistSource.FilePath,
                        Loaded: lootSnapshot.UserlistSource.Loaded),
                    IndexedPluginEntryCount: lootSnapshot.IndexedPluginEntryCount,
                    WarningCount: lootSnapshot.Warnings.Count),
            EngineOptions = engineOptions,
            Backups = backupSummary,
            LatestReport = new DiagnosticsLatestReportInfo(
                Included: latestReportArchivePath is not null,
                ArchivePath: latestReportArchivePath,
                RecordsTruncated: latestReportTruncated)
        };

        var json = JsonSerializer.Serialize(document, DiagnosticsJsonOptions);
        return _privacyRedactor.Redact(json, request.RedactPaths);
    }

    private static (string Version, string? Commit) ResolveAppVersionAndCommit(DiagnosticBundleRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.AppVersion))
        {
            return (request.AppVersion.Trim(), string.IsNullOrWhiteSpace(request.AppCommit) ? null : request.AppCommit.Trim());
        }

        var assembly = Assembly.GetEntryAssembly() ?? typeof(DiagnosticBundleService).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+', StringComparison.Ordinal);
            if (plusIndex > 0 && plusIndex + 1 < informational.Length)
            {
                var versionPart = informational[..plusIndex];
                var commitPart = !string.IsNullOrWhiteSpace(request.AppCommit)
                    ? request.AppCommit.Trim()
                    : informational[(plusIndex + 1)..];
                return (versionPart, commitPart);
            }

            return (informational, string.IsNullOrWhiteSpace(request.AppCommit) ? null : request.AppCommit.Trim());
        }

        var version = assembly.GetName().Version?.ToString() ?? "0.0.0";
        return (version, string.IsNullOrWhiteSpace(request.AppCommit) ? null : request.AppCommit.Trim());
    }

    private static string ResolveMutagenVersion()
    {
        const string mutagenCoreName = "Mutagen.Bethesda.Core";

        var loaded = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(static a => string.Equals(a.GetName().Name, mutagenCoreName, StringComparison.OrdinalIgnoreCase));

        if (loaded is not null)
        {
            return ExtractAssemblyVersion(loaded);
        }

        var referenced = typeof(DiagnosticBundleService).Assembly
            .GetReferencedAssemblies()
            .FirstOrDefault(static a => string.Equals(a.Name, mutagenCoreName, StringComparison.OrdinalIgnoreCase));

        if (referenced is not null)
        {
            try
            {
                var assembly = Assembly.Load(referenced);
                return ExtractAssemblyVersion(assembly);
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or FileLoadException)
            {
                return referenced.Version?.ToString() ?? "unknown";
            }
        }

        return "unknown";
    }

    private static string ExtractAssemblyVersion(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational;
        }

        return assembly.GetName().Version?.ToString() ?? "unknown";
    }

    private ResolvedGameEnvironment? ResolveGameEnvironment(
        DiagnosticBundleRequest request,
        TargetGameSettings gameSettings,
        List<string> warnings)
    {
        if (request.GameEnvironment is not null)
        {
            return request.GameEnvironment;
        }

        if (_gameDiscoveryService is null)
        {
            return null;
        }

        try
        {
            return _gameDiscoveryService.ResolveEnvironment(request.TargetGame, gameSettings);
        }
        catch (Exception ex)
        {
            warnings.Add($"Game environment discovery failed: {ex.Message}");
            _logger.LogWarning(ex, "Game environment discovery failed while creating Diagnostic Bundle for {TargetGame}.", request.TargetGame);
            return null;
        }
    }

    private async Task<LootMetadataSnapshot?> ResolveLootSnapshotAsync(
        DiagnosticBundleRequest request,
        TargetGameSettings gameSettings,
        AppSettings currentSettings,
        ResolvedGameEnvironment? resolvedEnvironment,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (request.LootSnapshot is not null)
        {
            return request.LootSnapshot;
        }

        if (_lootMetadataService is null)
        {
            return null;
        }

        try
        {
            var options = new LootLoadOptions
            {
                GameInstallPath = resolvedEnvironment?.SelectedInstallation?.GameDirectory,
                CustomUserlistPath = gameSettings.CustomLootUserlistPath,
                EnableUserlist = currentSettings.EnableLootUserlist
            };

            return await _lootMetadataService.LoadAsync(request.TargetGame, options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            warnings.Add($"LOOT metadata inspection failed: {ex.Message}");
            _logger.LogWarning(ex, "LOOT metadata inspection failed while creating Diagnostic Bundle for {TargetGame}.", request.TargetGame);
            return null;
        }
    }

    private DiagnosticsEngineOptionsInfo ResolveEngineOptions(
        DiagnosticBundleRequest request,
        AppSettings currentSettings)
    {
        var req = request.EngineOptions;
        var fromSettings = currentSettings.ToCleaningEngineOptions();
        var defaults = _defaultEngineOptions;

        var merged = new CleaningEngineOptions
        {
            MasterCacheSoftCeilingBytes = PositiveOrNull(req?.MasterCacheSoftCeilingBytes)
                ?? PositiveOrNull(fromSettings.MasterCacheSoftCeilingBytes)
                ?? PositiveOrNull(defaults?.MasterCacheSoftCeilingBytes),
            MaxOpenMasterHandles = PositiveOrNull(req?.MaxOpenMasterHandles)
                ?? PositiveOrNull(fromSettings.MaxOpenMasterHandles)
                ?? PositiveOrNull(defaults?.MaxOpenMasterHandles),
            PassSpillThresholdBytes = PositiveOrNull(req?.PassSpillThresholdBytes)
                ?? PositiveOrNull(fromSettings.PassSpillThresholdBytes)
                ?? PositiveOrNull(defaults?.PassSpillThresholdBytes),
            DryRunTotalRamBudgetBytes = PositiveOrNull(req?.DryRunTotalRamBudgetBytes)
                ?? PositiveOrNull(fromSettings.DryRunTotalRamBudgetBytes)
                ?? PositiveOrNull(defaults?.DryRunTotalRamBudgetBytes)
        };

        var memorySnapshot = SystemMemoryStatusProbe.Instance.GetMemoryStatus();
        return new DiagnosticsEngineOptionsInfo(
            MasterCacheSoftCeilingBytes: MasterCachePolicyDefaults.ComputeEffectiveSoftMemoryCeilingBytes(merged, memorySnapshot),
            MaxOpenMasterHandles: MasterCachePolicyDefaults.ComputeEffectiveMaxOpenMasterHandles(merged),
            PassSpillThresholdBytes: merged.PassSpillThresholdBytes ?? RunSpillBufferManager.DefaultPassSpillThresholdBytes,
            DryRunTotalRamBudgetBytes: merged.DryRunTotalRamBudgetBytes ?? RunSpillBufferManager.DefaultDryRunTotalRamBudgetBytes);
    }

    private static long? PositiveOrNull(long? value) => value is > 0 ? value : null;

    private static int? PositiveOrNull(int? value) => value is > 0 ? value : null;

    private (byte[] Utf8Bytes, bool RecordsTruncated) PrepareLatestReportPayload(
        DiagnosticLatestReportPayload latestReport,
        bool redactPaths,
        List<string>? warnings)
    {
        var payloadText = _privacyRedactor.Redact(latestReport.JsonContent, redactPaths);
        var payloadBytes = Utf8NoBom.GetBytes(payloadText);
        var truncated = latestReport.RecordsTruncated;

        if (payloadBytes.Length > MaxLatestReportUncompressedBytes)
        {
            try
            {
                var retruncated = _jsonReportFormatter.TruncateExistingJson(payloadBytes, MaxLatestReportUncompressedBytes);
                payloadBytes = retruncated.Utf8Bytes;
                truncated = truncated || retruncated.RecordsTruncated;
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException)
            {
                warnings?.Add($"Latest Cleaning Report exceeded the 5 MiB cap after privacy redaction and could not be re-truncated: {ex.Message}");
                _logger.LogWarning(
                    ex,
                    "Failed to re-truncate privacy-redacted Cleaning Report JSON to {MaxBytes} bytes.",
                    MaxLatestReportUncompressedBytes);
            }
        }

        return (payloadBytes, truncated);
    }

    private async Task<DiagnosticsBackupsSummary?> ResolveBackupSummaryAsync(
        TargetGame targetGame,
        string? backupRootOverride,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (_backupService is null)
        {
            return null;
        }

        try
        {
            // Pass activeDataDirectory: null so diagnostics only reads Backup manifests without hashing Data/ Plugin binaries.
            var listing = await _backupService
                .ListRunsAsync(targetGame, activeDataDirectory: null, backupRootOverride, cancellationToken)
                .ConfigureAwait(false);

            var runSummaries = listing.Runs.Select(static run => new DiagnosticsBackupRunSummary(
                RunId: run.Manifest.RunId,
                FolderName: run.FolderName,
                CreatedAtUtc: run.Manifest.CreatedAtUtc,
                TargetGame: run.Manifest.TargetGame,
                DataPath: run.Manifest.DataPath,
                PluginCount: run.Manifest.Plugins.Count,
                TotalSizeBytes: run.TotalSizeBytes,
                Plugins: run.Manifest.Plugins.Select(static p => new DiagnosticsBackupPluginSummary(
                    PluginFileName: p.PluginFileName,
                    PreCleanCrc32: p.FormattedPreCleanCrc32,
                    PostCleanCrc32: p.FormattedPostCleanCrc32,
                    PreCleanFileSize: p.PreCleanFileSize,
                    PostCleanFileSize: p.PostCleanFileSize,
                    ItmRemoved: p.ItmRemoved,
                    UdrRepaired: p.UdrRepaired,
                    RestoredAtUtc: p.RestoredAtUtc)).ToArray())).ToArray();

            var warningSummaries = listing.Warnings.Select(static w => new DiagnosticsBackupWarningSummary(
                FolderName: w.FolderName,
                Reason: w.Reason)).ToArray();

            return new DiagnosticsBackupsSummary(
                TotalDiskUsageBytes: listing.TotalDiskUsageBytes,
                RunCount: runSummaries.Length,
                Runs: runSummaries,
                Warnings: warningSummaries);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            warnings.Add($"Backup manifest inspection failed: {ex.Message}");
            _logger.LogWarning(ex, "Backup manifest inspection failed while creating Diagnostic Bundle for {TargetGame}.", targetGame);
            return null;
        }
    }

    private async Task<string?> TryReadSharedUtf8TextAsync(
        string filePath,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 65_536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var fileName = Path.GetFileName(filePath);
            warnings.Add($"Skipped unreadable file '{fileName}': {ex.Message}");
            _logger.LogWarning(ex, "Skipped unreadable file '{FilePath}' while creating Diagnostic Bundle.", filePath);
            return null;
        }
    }

    internal static bool IsPathExcluded(
        string? sourceFilePath,
        string? archiveEntryPath,
        IReadOnlyList<string> excludedBackupRoots)
    {
        if (!string.IsNullOrWhiteSpace(sourceFilePath))
        {
            if (HasForbiddenExtension(sourceFilePath))
            {
                return true;
            }

            foreach (var backupRoot in excludedBackupRoots)
            {
                if (PathNormalization.IsEqualOrSubdirectory(sourceFilePath, backupRoot))
                {
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(archiveEntryPath))
        {
            if (HasForbiddenExtension(archiveEntryPath))
            {
                return true;
            }

            var normalizedEntry = archiveEntryPath.Replace('\\', '/').TrimStart('/');
            if (normalizedEntry.StartsWith("backups/", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasForbiddenExtension(string pathOrFileName)
    {
        var extension = Path.GetExtension(pathOrFileName);
        return !string.IsNullOrEmpty(extension) && ForbiddenExtensions.Contains(extension);
    }

    private static void ValidateRequest(DiagnosticBundleRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.TargetGame))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.TargetGame, "Unsupported Target Game.");
        }
    }

    private IReadOnlyList<string> ResolveExcludedBackupRoots()
    {
        var roots = new List<string>();
        AddNormalizedRoot(roots, _paths.BackupsDirectory);

        var backupOverride = _settingsService?.Current.BackupRootOverride;
        AddNormalizedRoot(roots, backupOverride);

        if (_backupService is not null)
        {
            try
            {
                AddNormalizedRoot(roots, _backupService.ResolveBackupRoot(backupOverride));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                // Ignore invalid custom root during exclusion list building; BackupsDirectory is still excluded.
            }
        }

        return roots;
    }

    private static void AddNormalizedRoot(List<string> roots, string? candidate)
    {
        var normalized = PathNormalization.TryNormalizeDirectoryPath(candidate);
        if (normalized is null)
        {
            return;
        }

        if (!roots.Contains(normalized, PathNormalization.PathComparer))
        {
            roots.Add(normalized);
        }
    }

    private IReadOnlyList<BundledSourceFile> DiscoverLogFiles(IReadOnlyList<string> excludedBackupRoots)
    {
        if (string.IsNullOrWhiteSpace(_paths.LogsDirectory) || !Directory.Exists(_paths.LogsDirectory))
        {
            return Array.Empty<BundledSourceFile>();
        }

        var candidates = new List<FileInfo>();
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(_paths.LogsDirectory, "*", SearchOption.TopDirectoryOnly))
            {
                if (!Path.GetExtension(filePath).Equals(".log", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fileName = Path.GetFileName(filePath);
                var archivePath = $"logs/{fileName}";
                if (IsPathExcluded(filePath, archivePath, excludedBackupRoots))
                {
                    continue;
                }

                candidates.Add(new FileInfo(filePath));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to enumerate log directory '{LogsDirectory}' for Diagnostic Bundle.", _paths.LogsDirectory);
            return Array.Empty<BundledSourceFile>();
        }

        return candidates
            .OrderByDescending(static f => f.LastWriteTimeUtc)
            .ThenByDescending(static f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxLogFiles)
            .Select(static f => new BundledSourceFile(f.FullName, $"logs/{f.Name}", DiagnosticBundleEntryKind.Log))
            .ToArray();
    }

    private IReadOnlyList<BundledSourceFile> DiscoverConfigFiles(IReadOnlyList<string> excludedBackupRoots)
    {
        var results = new List<BundledSourceFile>();
        var seenArchivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        TryAddConfigFile(results, seenArchivePaths, _paths.SettingsFilePath, "config/settings.json", DiagnosticBundleEntryKind.Config, excludedBackupRoots);
        TryAddConfigFile(results, seenArchivePaths, _paths.SkipListFilePath, "config/skiplist.json", DiagnosticBundleEntryKind.Config, excludedBackupRoots);

        if (!string.IsNullOrWhiteSpace(_paths.AppConfigRoot) && Directory.Exists(_paths.AppConfigRoot))
        {
            try
            {
                var quarantineFiles = Directory
                    .EnumerateFiles(_paths.AppConfigRoot, "*", SearchOption.TopDirectoryOnly)
                    .Where(static path =>
                    {
                        var name = Path.GetFileName(path);
                        return name.StartsWith(SettingsCorruptPrefix, StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith(SkipListCorruptPrefix, StringComparison.OrdinalIgnoreCase);
                    })
                    .Select(static path => new FileInfo(path))
                    .OrderByDescending(static f => f.LastWriteTimeUtc)
                    .ThenByDescending(static f => f.Name, StringComparer.OrdinalIgnoreCase);

                foreach (var file in quarantineFiles)
                {
                    TryAddConfigFile(
                        results,
                        seenArchivePaths,
                        file.FullName,
                        $"config/{file.Name}",
                        DiagnosticBundleEntryKind.QuarantinedConfig,
                        excludedBackupRoots);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Failed to enumerate AppConfigRoot '{AppConfigRoot}' for quarantined config files.", _paths.AppConfigRoot);
            }
        }

        return results;
    }

    private static void TryAddConfigFile(
        List<BundledSourceFile> results,
        HashSet<string> seenArchivePaths,
        string? sourcePath,
        string archivePath,
        DiagnosticBundleEntryKind kind,
        IReadOnlyList<string> excludedBackupRoots)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return;
        }

        if (IsPathExcluded(sourcePath, archivePath, excludedBackupRoots))
        {
            return;
        }

        if (seenArchivePaths.Add(archivePath))
        {
            results.Add(new BundledSourceFile(sourcePath, archivePath, kind));
        }
    }

    private async Task<DiagnosticLatestReportPayload?> TryLoadLatestReportAsync(
        TargetGame targetGame,
        List<string>? warnings,
        CancellationToken cancellationToken)
    {
        if (_latestReportProvider is null)
        {
            return null;
        }

        try
        {
            var payload = await _latestReportProvider
                .GetLatestReportJsonAsync(targetGame, MaxLatestReportUncompressedBytes, cancellationToken)
                .ConfigureAwait(false);

            if (payload is null || string.IsNullOrWhiteSpace(payload.JsonContent))
            {
                return null;
            }

            return payload;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = $"Latest Cleaning Report could not be loaded: {ex.Message}";
            warnings?.Add(message);
            _logger.LogWarning(ex, "Failed to load latest Cleaning Report for {TargetGame} while preparing Diagnostic Bundle.", targetGame);
            return null;
        }
    }

    private static string? BuildSafeReportArchivePath(string? requestedFileName, IReadOnlyList<string> excludedBackupRoots)
    {
        var candidateName = string.IsNullOrWhiteSpace(requestedFileName)
            ? DefaultLatestReportFileName
            : Path.GetFileName(requestedFileName.Trim());

        if (string.IsNullOrWhiteSpace(candidateName)
            || HasForbiddenExtension(candidateName)
            || !Path.GetExtension(candidateName).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            candidateName = DefaultLatestReportFileName;
        }

        var archivePath = $"report/{candidateName}";
        return IsPathExcluded(sourceFilePath: null, archivePath, excludedBackupRoots)
            ? null
            : archivePath;
    }

    private static IReadOnlyList<string> BuildPrivacyNotes(bool redactPaths)
        => redactPaths
            ? [
                "Privacy redaction is enabled by default: user profile, AppData, LocalAppData, Temp paths, usernames, and machine names are replaced with placeholders (<USERPROFILE>, <APPDATA>, <LOCALAPPDATA>, <TEMP>, <USER>, <MACHINE>).",
                "Plugin filenames (.esm, .esp, .esl) remain unredacted so Load Order and cleaning diagnostics stay actionable."
              ]
            : [
                "Privacy redaction is disabled by explicit opt-out: local file paths, usernames, and machine names will be included verbatim.",
                "Plugin filenames (.esm, .esp, .esl) remain unredacted."
              ];

    private static long? TryGetFileLength(string filePath)
    {
        try
        {
            return new FileInfo(filePath).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record BundledSourceFile(
        string SourcePath,
        string ArchivePath,
        DiagnosticBundleEntryKind Kind);

    private sealed record PendingArchiveEntry(
        string ArchivePath,
        DiagnosticBundleEntryKind Kind,
        byte[] Utf8Bytes,
        bool IsRedacted);

    private sealed record DiagnosticsDocument
    {
        public required int SchemaVersion { get; init; }
        public required DateTimeOffset GeneratedAtUtc { get; init; }
        public required TargetGame TargetGame { get; init; }
        public required bool RedactPaths { get; init; }
        public required DiagnosticsApplicationInfo Application { get; init; }
        public required DiagnosticsRuntimeInfo Runtime { get; init; }
        public DiagnosticsEnvironmentInfo? Environment { get; init; }
        public DiagnosticsLootInfo? Loot { get; init; }
        public required DiagnosticsEngineOptionsInfo EngineOptions { get; init; }
        public DiagnosticsBackupsSummary? Backups { get; init; }
        public required DiagnosticsLatestReportInfo LatestReport { get; init; }
    }

    private sealed record DiagnosticsApplicationInfo(
        string Version,
        string? Commit,
        AppConfigRootSource ConfigRootSource,
        bool IsPortable);

    private sealed record DiagnosticsRuntimeInfo(
        string OsDescription,
        string OsArchitecture,
        string ProcessArchitecture,
        string DotnetVersion,
        string ClrVersion,
        string MutagenVersion);

    private sealed record DiagnosticsEnvironmentInfo(
        RuntimeEnvironmentKind Kind,
        string Badge,
        string? ActiveDataDirectory,
        string? ActivePluginsTxtPath,
        bool IsManualDataOverride,
        bool IsUnsafeInstallLocation,
        string? LoadedUsvfsModule,
        string? VortexDeploymentMarkerPath);

    private sealed record DiagnosticsLootMasterlistInfo(
        LootMasterlistSourceKind Kind,
        string RepositoryName,
        string? Branch,
        string? FilePath,
        string? ETag,
        string? BundledCommitSha,
        DateTimeOffset? LastCheckedUtc,
        DateTimeOffset? LastUpdatedUtc);

    private sealed record DiagnosticsLootUserlistInfo(
        LootUserlistSourceKind Kind,
        string? FilePath,
        bool Loaded);

    private sealed record DiagnosticsLootInfo(
        DiagnosticsLootMasterlistInfo Masterlist,
        DiagnosticsLootUserlistInfo Userlist,
        int IndexedPluginEntryCount,
        int WarningCount);

    private sealed record DiagnosticsEngineOptionsInfo(
        long MasterCacheSoftCeilingBytes,
        int MaxOpenMasterHandles,
        long PassSpillThresholdBytes,
        long DryRunTotalRamBudgetBytes);

    private sealed record DiagnosticsBackupPluginSummary(
        string PluginFileName,
        string PreCleanCrc32,
        string PostCleanCrc32,
        long PreCleanFileSize,
        long PostCleanFileSize,
        int ItmRemoved,
        int UdrRepaired,
        DateTimeOffset? RestoredAtUtc);

    private sealed record DiagnosticsBackupRunSummary(
        Guid RunId,
        string FolderName,
        DateTimeOffset CreatedAtUtc,
        TargetGame TargetGame,
        string DataPath,
        int PluginCount,
        long TotalSizeBytes,
        IReadOnlyList<DiagnosticsBackupPluginSummary> Plugins);

    private sealed record DiagnosticsBackupWarningSummary(
        string FolderName,
        string Reason);

    private sealed record DiagnosticsBackupsSummary(
        long TotalDiskUsageBytes,
        int RunCount,
        IReadOnlyList<DiagnosticsBackupRunSummary> Runs,
        IReadOnlyList<DiagnosticsBackupWarningSummary> Warnings);

    private sealed record DiagnosticsLatestReportInfo(
        bool Included,
        string? ArchivePath,
        bool RecordsTruncated);
}
