using System.Globalization;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Patching;

/// <summary>
/// Default OS-backed spill file stream factory writing into the run's temp spill folder.
/// </summary>
public sealed class SystemSpillFileStreamFactory : ISpillFileStreamFactory
{
    private const int SpillBufferSize = 65_536;

    public static SystemSpillFileStreamFactory Instance { get; } = new();

    public Stream CreateWriteStream(string filePath, long expectedLength)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedLength);

        return new FileStream(
            filePath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: SpillBufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }
}

/// <summary>
/// Manages transient pass buffers (&gt; 64 MiB spill) and chained Dry Run Master buffers
/// (&gt; 256 MiB cumulative RAM budget spill) inside <c>&lt;Temp&gt;\AutoQACNative\runs\&lt;pid&gt;_&lt;runId&gt;\</c>.
/// </summary>
public sealed class RunSpillBufferManager : IRunSpillBufferManager
{
    public const long DefaultPassSpillThresholdBytes = 64L * 1024 * 1024;
    public const long DefaultDryRunTotalRamBudgetBytes = 256L * 1024 * 1024;

    private readonly ISpillFileStreamFactory _streamFactory;
    private readonly ILogger<RunSpillBufferManager> _logger;
    private readonly Lock _gate = new();
    private readonly HashSet<SpillableBuffer> _activeBuffers = [];
    private long _currentDryRunRamBytes;
    private int _spilledFileCount;
    private int _nextFileOrdinal;
    private bool _disposed;

    public RunSpillBufferManager(
        string runSpillDirectory,
        long passSpillThresholdBytes = DefaultPassSpillThresholdBytes,
        long dryRunTotalRamBudgetBytes = DefaultDryRunTotalRamBudgetBytes,
        ISpillFileStreamFactory? streamFactory = null,
        ILogger<RunSpillBufferManager>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runSpillDirectory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(passSpillThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dryRunTotalRamBudgetBytes);

        RunSpillDirectory = PathNormalization.NormalizeDirectoryPath(runSpillDirectory);
        PassSpillThresholdBytes = passSpillThresholdBytes;
        DryRunTotalRamBudgetBytes = dryRunTotalRamBudgetBytes;
        _streamFactory = streamFactory ?? SystemSpillFileStreamFactory.Instance;
        _logger = logger ?? NullLogger<RunSpillBufferManager>.Instance;
    }

    public string RunSpillDirectory { get; }
    public long PassSpillThresholdBytes { get; }
    public long DryRunTotalRamBudgetBytes { get; }

    public long CurrentDryRunRamBytes
    {
        get
        {
            lock (_gate)
            {
                return _currentDryRunRamBytes;
            }
        }
    }

    public int ActiveBufferCount
    {
        get
        {
            lock (_gate)
            {
                return _activeBuffers.Count;
            }
        }
    }

    public int SpilledFileCount
    {
        get
        {
            lock (_gate)
            {
                return _spilledFileCount;
            }
        }
    }

    public async Task<SpillableBuffer> WriteBufferAsync(
        long expectedOutputLength,
        SpillBufferCategory category,
        string label,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedOutputLength);
        ArgumentNullException.ThrowIfNull(writeAsync);
        cancellationToken.ThrowIfCancellationRequested();

        var (shouldSpill, reservedDryRunRam) = AcquireAllocationDecision(expectedOutputLength, category);
        if (!shouldSpill)
        {
            try
            {
                var bytes = await WriteInMemoryAsync(expectedOutputLength, writeAsync, cancellationToken)
                    .ConfigureAwait(false);
                return RegisterBuffer(new SpillableBuffer(bytes, category, OnBufferDisposed));
            }
            catch
            {
                if (reservedDryRunRam)
                {
                    ReleaseDryRunRam(expectedOutputLength);
                }

                throw;
            }
        }

        string? tempFilePath = null;
        try
        {
            tempFilePath = PrepareSpillFilePath(category, label);
            long writtenLength;
            await using (var stream = _streamFactory.CreateWriteStream(tempFilePath, expectedOutputLength))
            {
                await writeAsync(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                writtenLength = stream.Length;
            }

            ValidateWrittenLength(writtenLength, expectedOutputLength, tempFilePath);
            RecordSpilledFileCreated(tempFilePath, expectedOutputLength, category);
            return RegisterBuffer(new SpillableBuffer(tempFilePath, expectedOutputLength, category, OnBufferDisposed));
        }
        catch (OperationCanceledException)
        {
            AtomicFileWriter.TryDeleteFile(tempFilePath);
            throw;
        }
        catch (IOException ex)
        {
            AtomicFileWriter.TryDeleteFile(tempFilePath);
            throw CreateFatalSpillException(ex, tempFilePath, expectedOutputLength);
        }
        catch
        {
            AtomicFileWriter.TryDeleteFile(tempFilePath);
            throw;
        }
    }

    public void Dispose()
    {
        SpillableBuffer[] buffersToDispose;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            buffersToDispose = [.. _activeBuffers];
            _activeBuffers.Clear();
            _currentDryRunRamBytes = 0;
        }

        foreach (var buffer in buffersToDispose)
        {
            buffer.Dispose();
        }

        AtomicFileWriter.TryDeleteDirectoryRecursive(RunSpillDirectory);
    }

    private (bool ShouldSpill, bool ReservedDryRunRam) AcquireAllocationDecision(
        long expectedOutputLength,
        SpillBufferCategory category)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (expectedOutputLength > int.MaxValue || expectedOutputLength > PassSpillThresholdBytes)
            {
                return (true, false);
            }

            if (category == SpillBufferCategory.DryRunMasterBuffer)
            {
                if (_currentDryRunRamBytes + expectedOutputLength > DryRunTotalRamBudgetBytes)
                {
                    return (true, false);
                }

                _currentDryRunRamBytes += expectedOutputLength;
                return (false, true);
            }

            return (false, false);
        }
    }

    private void ReleaseDryRunRam(long bytes)
    {
        lock (_gate)
        {
            _currentDryRunRamBytes = Math.Max(0, _currentDryRunRamBytes - bytes);
        }
    }

    private SpillableBuffer RegisterBuffer(SpillableBuffer buffer)
    {
        var disposeImmediately = false;
        lock (_gate)
        {
            if (_disposed)
            {
                disposeImmediately = true;
            }
            else
            {
                _activeBuffers.Add(buffer);
            }
        }

        if (disposeImmediately)
        {
            buffer.Dispose();
            throw new ObjectDisposedException(nameof(RunSpillBufferManager));
        }

        return buffer;
    }

    private void OnBufferDisposed(SpillableBuffer buffer)
    {
        lock (_gate)
        {
            _activeBuffers.Remove(buffer);
            if (!buffer.IsSpilledToDisk && buffer.Category == SpillBufferCategory.DryRunMasterBuffer)
            {
                _currentDryRunRamBytes = Math.Max(0, _currentDryRunRamBytes - buffer.Length);
            }
        }

        if (buffer.IsSpilledToDisk)
        {
            AtomicFileWriter.TryDeleteFile(buffer.SpilledFilePath);
        }
    }

    private string PrepareSpillFilePath(SpillBufferCategory category, string label)
    {
        int ordinal;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ordinal = ++_nextFileOrdinal;
        }

        Directory.CreateDirectory(RunSpillDirectory);

        var prefix = category == SpillBufferCategory.DryRunMasterBuffer ? "dryrun" : "pass";
        var sanitized = SanitizeFileLabel(label);
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        var fileName = string.Create(
            CultureInfo.InvariantCulture,
            $"{prefix}_{ordinal:D4}_{sanitized}_{uniqueSuffix}.tmp");
        return Path.Combine(RunSpillDirectory, fileName);
    }

    private void RecordSpilledFileCreated(string filePath, long expectedLength, SpillBufferCategory category)
    {
        lock (_gate)
        {
            _spilledFileCount++;
        }

        _logger.LogInformation(
            "Spilled {Category} buffer ({LengthBytes:N0} bytes) to run temp file '{TempFilePath}'.",
            category,
            expectedLength,
            filePath);
    }

    private TempSpillFatalIOException CreateFatalSpillException(
        IOException inner,
        string? tempFilePath,
        long expectedLength)
    {
        var isDiskFull = TempSpillFatalIOException.IsDiskFullException(inner);
        var reason = isDiskFull
            ? "Temporary spill volume is out of disk space (disk full)"
            : "Failed to write temporary spill buffer due to an I/O error";

        var message = $"{reason} while spilling {expectedLength:N0} bytes under '{RunSpillDirectory}'"
            + (tempFilePath is not null ? $" (file '{Path.GetFileName(tempFilePath)}')" : string.Empty)
            + $": {inner.Message}";

        _logger.LogError(inner, "{Message}", message);
        return new TempSpillFatalIOException(message, RunSpillDirectory, tempFilePath, isDiskFull, inner);
    }

    private static async Task<byte[]> WriteInMemoryAsync(
        long expectedOutputLength,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken)
    {
        var length = checked((int)expectedOutputLength);
        var bytes = length == 0 ? Array.Empty<byte>() : new byte[length];
        using var stream = new MemoryStream(bytes, writable: true);
        await writeAsync(stream, cancellationToken).ConfigureAwait(false);
        ValidateWrittenLength(stream.Position, expectedOutputLength, targetDescription: "in-memory buffer");
        return bytes;
    }

    private static void ValidateWrittenLength(long actualLength, long expectedLength, string targetDescription)
    {
        if (actualLength != expectedLength)
        {
            throw new InvalidDataException(
                $"Spill buffer write length mismatch for '{targetDescription}': expected {expectedLength} bytes, wrote {actualLength} bytes.");
        }
    }

    private static string SanitizeFileLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "plugin";
        }

        var trimmed = label.Trim();
        var maxLen = Math.Min(trimmed.Length, 48);
        var sb = new StringBuilder(maxLen);
        for (var i = 0; i < maxLen; i++)
        {
            var ch = trimmed[i];
            sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '_');
        }

        return sb.Length > 0 ? sb.ToString() : "plugin";
    }
}

/// <summary>
/// DI-friendly factory creating isolated per-run <see cref="RunSpillBufferManager"/> instances.
/// </summary>
public sealed class SpillBufferManagerFactory : ISpillBufferManagerFactory
{
    private readonly IAppPaths _appPaths;
    private readonly CleaningEngineOptions _options;
    private readonly ISpillFileStreamFactory _streamFactory;
    private readonly ILoggerFactory? _loggerFactory;

    public SpillBufferManagerFactory(
        IAppPaths appPaths,
        CleaningEngineOptions options,
        ISpillFileStreamFactory? streamFactory = null,
        ILoggerFactory? loggerFactory = null)
    {
        _appPaths = appPaths ?? throw new ArgumentNullException(nameof(appPaths));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _streamFactory = streamFactory ?? SystemSpillFileStreamFactory.Instance;
        _loggerFactory = loggerFactory;
    }

    public IRunSpillBufferManager CreateRunManager(string? runId = null)
    {
        var effectiveRunId = string.IsNullOrWhiteSpace(runId)
            ? Guid.NewGuid().ToString("N")[..12]
            : runId.Trim();

        var runSpillDirectory = _appPaths.GetRunSpillDirectory(Environment.ProcessId, effectiveRunId);
        var passThreshold = _options.PassSpillThresholdBytes ?? RunSpillBufferManager.DefaultPassSpillThresholdBytes;
        var dryRunBudget = _options.DryRunTotalRamBudgetBytes ?? RunSpillBufferManager.DefaultDryRunTotalRamBudgetBytes;

        var logger = _loggerFactory?.CreateLogger<RunSpillBufferManager>()
            ?? NullLogger<RunSpillBufferManager>.Instance;

        return new RunSpillBufferManager(
            runSpillDirectory,
            passThreshold,
            dryRunBudget,
            _streamFactory,
            logger);
    }
}
