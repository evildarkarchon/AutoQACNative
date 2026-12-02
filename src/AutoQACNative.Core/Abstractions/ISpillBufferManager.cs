namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Distinguishes transient per-pass working buffers (spilled above 64 MiB) from chained
/// Dry Run Master buffers (additionally capped at 256 MiB total retained RAM).
/// </summary>
public enum SpillBufferCategory
{
    PassBuffer = 0,
    DryRunMasterBuffer = 1
}

/// <summary>
/// Fatal environment exception raised when writing a run-scoped temp spill buffer fails with an
/// <see cref="IOException"/> (such as temp-volume disk full). Partial temp files are cleaned up
/// before this exception is thrown so callers can abort remaining queued Plugins cleanly.
/// </summary>
public sealed class TempSpillFatalIOException : IOException
{
    private const int Win32ErrorDiskFullHResult = unchecked((int)0x80070070);
    private const int Win32ErrorHandleDiskFullHResult = unchecked((int)0x80070027);
    private const int PosixEnospc = 28;

    public bool IsDiskFull { get; }
    public string? TempFilePath { get; }
    public string RunSpillDirectory { get; }

    public TempSpillFatalIOException(
        string message,
        string runSpillDirectory,
        string? tempFilePath,
        bool isDiskFull,
        IOException innerException)
        : base(message, innerException)
    {
        RunSpillDirectory = runSpillDirectory;
        TempFilePath = tempFilePath;
        IsDiskFull = isDiskFull;
        HResult = innerException.HResult;
    }

    public static bool IsDiskFullException(IOException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception.HResult is Win32ErrorDiskFullHResult or Win32ErrorHandleDiskFullHResult)
        {
            return true;
        }

        if (!OperatingSystem.IsWindows() && (exception.HResult & 0xFFFF) == PosixEnospc)
        {
            return true;
        }

        return false;
    }
}

/// <summary>
/// OS-boundary factory for creating writable spill streams inside the run's temporary spill folder.
/// </summary>
public interface ISpillFileStreamFactory
{
    Stream CreateWriteStream(string filePath, long expectedLength);
}

/// <summary>
/// Materialized Plugin buffer stored either in a pre-sized byte array or spilled to a
/// run-scoped temp file under <c>&lt;Temp&gt;\AutoQACNative\runs\&lt;pid&gt;_&lt;runId&gt;\</c>.
/// </summary>
public sealed class SpillableBuffer : IDisposable
{
    private readonly byte[]? _inMemoryBytes;
    private readonly string? _spilledFilePath;
    private readonly Action<SpillableBuffer>? _onDisposed;
    private int _disposed;

    internal SpillableBuffer(
        byte[] inMemoryBytes,
        SpillBufferCategory category,
        Action<SpillableBuffer>? onDisposed)
    {
        _inMemoryBytes = inMemoryBytes ?? throw new ArgumentNullException(nameof(inMemoryBytes));
        Length = inMemoryBytes.Length;
        Category = category;
        _onDisposed = onDisposed;
    }

    internal SpillableBuffer(
        string spilledFilePath,
        long length,
        SpillBufferCategory category,
        Action<SpillableBuffer>? onDisposed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spilledFilePath);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        _spilledFilePath = spilledFilePath;
        Length = length;
        Category = category;
        _onDisposed = onDisposed;
    }

    public long Length { get; }
    public SpillBufferCategory Category { get; }
    public bool IsSpilledToDisk => _spilledFilePath is not null;
    public string? SpilledFilePath => _spilledFilePath;
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Opens a fresh independent read-only stream over this buffer's bytes.
    /// </summary>
    public Stream OpenReadStream()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (_inMemoryBytes is not null)
        {
            return new MemoryStream(_inMemoryBytes, writable: false);
        }

        return new FileStream(
            _spilledFilePath!,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            bufferSize: 65_536,
            FileOptions.SequentialScan);
    }

    public bool TryGetInMemoryBytes(out ReadOnlyMemory<byte> bytes)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        if (_inMemoryBytes is not null)
        {
            bytes = _inMemoryBytes;
            return true;
        }

        bytes = ReadOnlyMemory<byte>.Empty;
        return false;
    }

    public PluginPayloadSource ToPayloadSource()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        return _inMemoryBytes is not null
            ? PluginPayloadSource.FromBytes(_inMemoryBytes)
            : PluginPayloadSource.FromFile(_spilledFilePath!);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _onDisposed?.Invoke(this);
    }
}

/// <summary>
/// Manages per-run pass and chained Dry Run Master buffers, spilling large or over-budget
/// payloads to <c>&lt;Temp&gt;\AutoQACNative\runs\&lt;pid&gt;_&lt;runId&gt;\</c> and cleaning up on disposal.
/// </summary>
public interface IRunSpillBufferManager : IDisposable
{
    string RunSpillDirectory { get; }
    long PassSpillThresholdBytes { get; }
    long DryRunTotalRamBudgetBytes { get; }
    long CurrentDryRunRamBytes { get; }
    int ActiveBufferCount { get; }
    int SpilledFileCount { get; }

    Task<SpillableBuffer> WriteBufferAsync(
        long expectedOutputLength,
        SpillBufferCategory category,
        string label,
        Func<Stream, CancellationToken, Task> writeAsync,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Creates isolated per-run <see cref="IRunSpillBufferManager"/> instances honoring
/// <see cref="Domain.CleaningEngineOptions"/> and <see cref="IAppPaths"/>.
/// </summary>
public interface ISpillBufferManagerFactory
{
    IRunSpillBufferManager CreateRunManager(string? runId = null);
}
