using System.Globalization;
using System.IO.Compression;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Storage;

/// <summary>
/// Validates Alternate Output Directory isolation from active Data/ and creates run-scoped
/// loose flat-file or flat archive-root mod-manager .zip output sessions.
/// </summary>
public sealed class AlternateOutputService : IAlternateOutputService
{
    private readonly IAppPaths _paths;
    private readonly IPluginCrc32Hasher _crc32Hasher;
    private readonly IDiskSpaceProbe _diskSpaceProbe;
    private readonly IAtomicFileMover _atomicFileMover;
    private readonly ILogger<AlternateOutputService> _logger;
    private readonly TimeProvider _timeProvider;

    public AlternateOutputService(
        IAppPaths paths,
        IPluginCrc32Hasher crc32Hasher,
        IDiskSpaceProbe? diskSpaceProbe = null,
        IAtomicFileMover? atomicFileMover = null,
        ILogger<AlternateOutputService>? logger = null,
        TimeProvider? timeProvider = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _crc32Hasher = crc32Hasher ?? throw new ArgumentNullException(nameof(crc32Hasher));
        _diskSpaceProbe = diskSpaceProbe ?? SystemDiskSpaceProbe.Instance;
        _atomicFileMover = atomicFileMover ?? SystemAtomicFileMover.Instance;
        _logger = logger ?? NullLogger<AlternateOutputService>.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public AlternateOutputValidationResult ValidateOutputDirectory(string dataDirectory, string? outputDirectory)
        => ValidateOutputDirectoryCore(dataDirectory, outputDirectory);

    internal static AlternateOutputValidationResult ValidateOutputDirectoryCore(string dataDirectory, string? outputDirectory)
    {
        var normalizedData = PathNormalization.TryNormalizeDirectoryPath(dataDirectory);
        if (normalizedData is null)
        {
            return new AlternateOutputValidationResult(
                IsValid: false,
                NormalizedOutputDirectory: null,
                ErrorMessage: $"Active Data directory '{dataDirectory}' is not a valid path.");
        }

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return new AlternateOutputValidationResult(
                IsValid: false,
                NormalizedOutputDirectory: null,
                ErrorMessage: "Alternate Output Directory must be specified.");
        }

        var normalizedOutput = PathNormalization.TryNormalizeDirectoryPath(outputDirectory);
        if (normalizedOutput is null)
        {
            return new AlternateOutputValidationResult(
                IsValid: false,
                NormalizedOutputDirectory: null,
                ErrorMessage: $"Alternate Output Directory '{outputDirectory}' is not a valid directory path.");
        }

        if (File.Exists(normalizedOutput))
        {
            return new AlternateOutputValidationResult(
                IsValid: false,
                NormalizedOutputDirectory: null,
                ErrorMessage: $"Alternate Output Directory '{normalizedOutput}' points to an existing file, not a directory.");
        }

        if (PathNormalization.IsEqualOrSubdirectory(normalizedOutput, normalizedData))
        {
            return new AlternateOutputValidationResult(
                IsValid: false,
                NormalizedOutputDirectory: null,
                ErrorMessage: $"Alternate Output Directory '{normalizedOutput}' must lie strictly outside active Data directory '{normalizedData}'. Use in-place mode instead.");
        }

        return new AlternateOutputValidationResult(
            IsValid: true,
            NormalizedOutputDirectory: normalizedOutput,
            ErrorMessage: null);
    }

    public IAlternateOutputSession BeginRunSession(AlternateOutputSessionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RunId == Guid.Empty)
        {
            throw new ArgumentException("RunId must not be empty.", nameof(request));
        }

        if (!Enum.IsDefined(request.TargetGame))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.TargetGame, "Unsupported Target Game.");
        }

        var validation = ValidateOutputDirectory(request.DataDirectory, request.OutputDirectory);
        if (!validation.IsValid || validation.NormalizedOutputDirectory is null)
        {
            throw new ArgumentException(validation.ErrorMessage, nameof(request));
        }

        var normalizedDataDir = PathNormalization.NormalizeDirectoryPath(request.DataDirectory);
        var stagingDir = request.ArchiveAsZip
            ? Path.Combine(_paths.GetRunSpillDirectory(Environment.ProcessId, request.RunId.ToString("N")), "alt-output")
            : null;

        return new AlternateOutputSession(
            request.RunId,
            request.TargetGame,
            normalizedDataDir,
            validation.NormalizedOutputDirectory,
            request.ArchiveAsZip,
            stagingDir,
            _crc32Hasher,
            _diskSpaceProbe,
            _atomicFileMover,
            _timeProvider,
            _logger);
    }

    private sealed class AlternateOutputSession : IAlternateOutputSession
    {
        private readonly string? _stagingDirectory;
        private readonly IPluginCrc32Hasher _crc32Hasher;
        private readonly IDiskSpaceProbe _diskSpaceProbe;
        private readonly IAtomicFileMover _atomicFileMover;
        private readonly TimeProvider _timeProvider;
        private readonly ILogger _logger;
        private readonly Dictionary<PluginKey, (string FileName, string FilePath)> _cleanedInCurrentRun = [];
        private readonly List<PluginKey> _emittedOrder = [];
        private AlternateOutputFinalizeResult? _finalizeResult;
        private bool _disposed;

        public AlternateOutputSession(
            Guid runId,
            TargetGame targetGame,
            string dataDirectory,
            string outputDirectory,
            bool archiveAsZip,
            string? stagingDirectory,
            IPluginCrc32Hasher crc32Hasher,
            IDiskSpaceProbe diskSpaceProbe,
            IAtomicFileMover atomicFileMover,
            TimeProvider timeProvider,
            ILogger logger)
        {
            RunId = runId;
            TargetGame = targetGame;
            DataDirectory = dataDirectory;
            OutputDirectory = outputDirectory;
            ArchiveAsZip = archiveAsZip;
            _stagingDirectory = stagingDirectory;
            _crc32Hasher = crc32Hasher;
            _diskSpaceProbe = diskSpaceProbe;
            _atomicFileMover = atomicFileMover;
            _timeProvider = timeProvider;
            _logger = logger;
        }

        public Guid RunId { get; }
        public TargetGame TargetGame { get; }
        public string DataDirectory { get; }
        public string OutputDirectory { get; }
        public bool ArchiveAsZip { get; }
        public int CleanedPluginCount => _emittedOrder.Count;

        public string ResolvePluginReadPath(PluginKey plugin)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (plugin.IsNull)
            {
                throw new ArgumentException("PluginKey must not be null.", nameof(plugin));
            }

            if (_cleanedInCurrentRun.TryGetValue(plugin, out var currentRun))
            {
                return currentRun.FilePath;
            }

            return Path.Combine(DataDirectory, AtomicFileWriter.ResolveExactFileNameOnDisk(DataDirectory, plugin.FileName));
        }

        public async Task<AlternateOutputWriteResult> WriteCleanedPluginAsync(
            AlternateOutputWriteRequest request,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finalizeResult is not null)
            {
                throw new InvalidOperationException("Cannot write Plugins to an Alternate Output session after FinalizeAsync has completed.");
            }

            ArgumentNullException.ThrowIfNull(request);
            if (request.Plugin.IsNull)
            {
                throw new ArgumentException("PluginKey must not be null.", nameof(request));
            }

            ArgumentNullException.ThrowIfNull(request.PatchedPayload);

            var exactFileName = AtomicFileWriter.ResolveExactFileNameOnDisk(DataDirectory, request.Plugin.FileName);
            var sourcePath = Path.Combine(DataDirectory, exactFileName);
            uint preCleanCrc32;
            if (request.PreCleanCrc32 is { } suppliedPreCrc)
            {
                preCleanCrc32 = suppliedPreCrc;
            }
            else if (File.Exists(sourcePath))
            {
                preCleanCrc32 = await _crc32Hasher.ComputeCrc32Async(sourcePath, bypassCache: true, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                return new AlternateOutputWriteResult
                {
                    Plugin = request.Plugin,
                    Status = PluginCommitStatus.Failed,
                    ErrorMessage = $"Source Plugin '{sourcePath}' does not exist in Data/."
                };
            }

            // Zero-change guard: AlreadyClean Plugins are never copied or emitted.
            if (request.ItmRemoved <= 0 && request.UdrRepaired <= 0)
            {
                return new AlternateOutputWriteResult
                {
                    Plugin = request.Plugin,
                    Status = PluginCommitStatus.AlreadyClean,
                    PreCleanCrc32 = preCleanCrc32,
                    PostCleanCrc32 = preCleanCrc32
                };
            }

            var postCleanFileSize = request.PatchedPayload.Length;
            var postCleanCrc32 = await request.PatchedPayload.ComputeCrc32Async(_crc32Hasher, cancellationToken)
                .ConfigureAwait(false);

            // Identical CRC-32 guard: AlreadyClean Plugins are never copied or emitted.
            if (postCleanCrc32 == preCleanCrc32)
            {
                return new AlternateOutputWriteResult
                {
                    Plugin = request.Plugin,
                    Status = PluginCommitStatus.AlreadyClean,
                    PreCleanCrc32 = preCleanCrc32,
                    PostCleanCrc32 = postCleanCrc32,
                    PostCleanFileSize = postCleanFileSize
                };
            }

            var writeDirectory = ArchiveAsZip ? _stagingDirectory! : OutputDirectory;
            var destinationPath = Path.Combine(writeDirectory, exactFileName);

            if (!ArchiveAsZip && AtomicFileWriter.IsFileReadOnly(destinationPath))
            {
                return new AlternateOutputWriteResult
                {
                    Plugin = request.Plugin,
                    Status = PluginCommitStatus.Failed,
                    PreCleanCrc32 = preCleanCrc32,
                    PostCleanCrc32 = postCleanCrc32,
                    PostCleanFileSize = postCleanFileSize,
                    ErrorMessage = $"Existing output Plugin '{destinationPath}' is marked ReadOnly. Clear the ReadOnly attribute before overwriting."
                };
            }

            var availableSpace = _diskSpaceProbe.TryGetAvailableFreeSpaceBytes(writeDirectory);
            if (availableSpace is { } freeBytes && freeBytes < postCleanFileSize)
            {
                return new AlternateOutputWriteResult
                {
                    Plugin = request.Plugin,
                    Status = PluginCommitStatus.Failed,
                    PreCleanCrc32 = preCleanCrc32,
                    PostCleanCrc32 = postCleanCrc32,
                    PostCleanFileSize = postCleanFileSize,
                    ErrorMessage = $"Insufficient free disk space to write '{exactFileName}' into '{writeDirectory}': "
                        + $"need {postCleanFileSize:N0} bytes, only {freeBytes:N0} bytes available."
                };
            }

            var overwroteExisting = !ArchiveAsZip && File.Exists(destinationPath);
            string? tempPath = null;
            var committed = false;

            try
            {
                Directory.CreateDirectory(writeDirectory);
                tempPath = AtomicFileWriter.BuildPluginTempFilePath(writeDirectory, exactFileName);

                await AtomicFileWriter.WriteStreamDurableAsync(
                    tempPath,
                    (stream, ct) => request.PatchedPayload.WriteToStreamAsync(stream, ct),
                    cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                _atomicFileMover.MoveOverwrite(tempPath, destinationPath);
                committed = true;

                if (!_cleanedInCurrentRun.ContainsKey(request.Plugin))
                {
                    _emittedOrder.Add(request.Plugin);
                }

                _cleanedInCurrentRun[request.Plugin] = (exactFileName, destinationPath);

                return new AlternateOutputWriteResult
                {
                    Plugin = request.Plugin,
                    Status = PluginCommitStatus.Committed,
                    PreCleanCrc32 = preCleanCrc32,
                    PostCleanCrc32 = postCleanCrc32,
                    PostCleanFileSize = postCleanFileSize,
                    OutputFilePath = destinationPath,
                    OverwroteExistingOutput = overwroteExisting
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new AlternateOutputWriteResult
                {
                    Plugin = request.Plugin,
                    Status = PluginCommitStatus.Failed,
                    PreCleanCrc32 = preCleanCrc32,
                    PostCleanCrc32 = postCleanCrc32,
                    PostCleanFileSize = postCleanFileSize,
                    ErrorMessage = $"Failed to write cleaned Plugin '{exactFileName}' to '{destinationPath}': {ex.Message}"
                };
            }
            finally
            {
                if (!committed)
                {
                    AtomicFileWriter.TryDeleteFile(tempPath);
                }
            }
        }

        public async Task<AlternateOutputFinalizeResult> FinalizeAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finalizeResult is not null)
            {
                return _finalizeResult;
            }

            if (!ArchiveAsZip)
            {
                _finalizeResult = new AlternateOutputFinalizeResult(
                    ArchiveAsZip: false,
                    OutputDirectory: OutputDirectory,
                    ArchiveFilePath: null,
                    CleanedPluginCount: _emittedOrder.Count,
                    EmittedPlugins: _emittedOrder.ToArray());
                return _finalizeResult;
            }

            if (_emittedOrder.Count == 0)
            {
                CleanupStagingDirectories();
                _finalizeResult = new AlternateOutputFinalizeResult(
                    ArchiveAsZip: true,
                    OutputDirectory: OutputDirectory,
                    ArchiveFilePath: null,
                    CleanedPluginCount: 0,
                    EmittedPlugins: Array.Empty<PluginKey>());
                return _finalizeResult;
            }

            long totalStagedBytes = 0;
            foreach (var plugin in _emittedOrder)
            {
                var (_, stagedPath) = _cleanedInCurrentRun[plugin];
                totalStagedBytes += new FileInfo(stagedPath).Length;
            }

            var availableSpace = _diskSpaceProbe.TryGetAvailableFreeSpaceBytes(OutputDirectory);
            if (availableSpace is { } freeBytes && freeBytes < totalStagedBytes)
            {
                throw new IOException(
                    $"Insufficient free disk space in '{OutputDirectory}' to create .zip archive: "
                    + $"need up to {totalStagedBytes:N0} bytes, only {freeBytes:N0} bytes available.");
            }

            var timestamp = _timeProvider.GetUtcNow().ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            var archiveFileName = $"AutoQACNative_{TargetGame}_{timestamp}.zip";
            var finalArchivePath = Path.Combine(OutputDirectory, archiveFileName);

            if (AtomicFileWriter.IsFileReadOnly(finalArchivePath))
            {
                throw new UnauthorizedAccessException(
                    $"Target archive '{finalArchivePath}' is marked ReadOnly. Clear the ReadOnly attribute before exporting.");
            }

            var tempArchivePath = AtomicFileWriter.BuildPluginTempFilePath(OutputDirectory, archiveFileName, "tmp");
            var archiveCommitted = false;

            try
            {
                await AtomicFileWriter.WriteStreamDurableAsync(
                    tempArchivePath,
                    async (zipStream, ct) =>
                    {
                        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true);
                        foreach (var plugin in _emittedOrder)
                        {
                            ct.ThrowIfCancellationRequested();

                            var (exactFileName, stagedPath) = _cleanedInCurrentRun[plugin];
                            var entry = archive.CreateEntry(exactFileName, CompressionLevel.Optimal);

                            await using var sourceStream = new FileStream(
                                stagedPath,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete,
                                bufferSize: 65_536,
                                FileOptions.Asynchronous | FileOptions.SequentialScan);
                            await using var entryStream = entry.Open();
                            await sourceStream.CopyToAsync(entryStream, 65_536, ct).ConfigureAwait(false);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                _atomicFileMover.MoveOverwrite(tempArchivePath, finalArchivePath);
                archiveCommitted = true;

                CleanupStagingDirectories();

                _finalizeResult = new AlternateOutputFinalizeResult(
                    ArchiveAsZip: true,
                    OutputDirectory: OutputDirectory,
                    ArchiveFilePath: finalArchivePath,
                    CleanedPluginCount: _emittedOrder.Count,
                    EmittedPlugins: _emittedOrder.ToArray());

                _logger.LogInformation(
                    "Exported {Count} cleaned Plugin(s) to flat-root mod-manager archive '{ArchivePath}'.",
                    _emittedOrder.Count,
                    finalArchivePath);

                return _finalizeResult;
            }
            finally
            {
                if (!archiveCommitted)
                {
                    AtomicFileWriter.TryDeleteFile(tempArchivePath);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CleanupStagingDirectories();
        }

        private void CleanupStagingDirectories()
        {
            if (string.IsNullOrWhiteSpace(_stagingDirectory))
            {
                return;
            }

            AtomicFileWriter.TryDeleteDirectoryRecursive(_stagingDirectory);

            var runSpillDir = Path.GetDirectoryName(_stagingDirectory);
            if (!string.IsNullOrWhiteSpace(runSpillDir)
                && Directory.Exists(runSpillDir)
                && !Directory.EnumerateFileSystemEntries(runSpillDir).Any())
            {
                AtomicFileWriter.TryDeleteDirectoryRecursive(runSpillDir);
            }
        }
    }
}
