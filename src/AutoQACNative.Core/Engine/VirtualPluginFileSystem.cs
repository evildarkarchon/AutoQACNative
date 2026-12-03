using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using System.Runtime.InteropServices;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;
using Microsoft.Win32.SafeHandles;

namespace AutoQACNative.Core.Engine;

/// <summary>
/// Read-only virtual delegating <see cref="IFileSystem"/> wrapping the real file system while
/// overlaying in-flight pass buffers (<see cref="SpillableBuffer"/> / in-memory bytes) and
/// cleaned Master redirects (Dry Run or Alternate Output Directory) under logical <c>Data/</c> paths.
/// Preserves disk-backed <c>Strings\</c>, <c>.bsa</c>/<c>.ba2</c>, INI, and <c>plugins.txt</c> lookups
/// without ever writing to <c>Data/</c>.
/// </summary>
public sealed class VirtualPluginFileSystem : IFileSystem
{
    private readonly IFileSystem _inner;
    private readonly ConcurrentDictionary<string, VirtualFileEntry> _overlays = new(PathNormalization.PathComparer);
    private readonly VirtualFile _file;
    private readonly VirtualFileStreamFactory _fileStream;
    private readonly VirtualFileInfoFactory _fileInfo;

    public VirtualPluginFileSystem(IFileSystem? inner = null)
    {
        _inner = inner ?? new FileSystem();
        _file = new VirtualFile(this, _inner.File);
        _fileStream = new VirtualFileStreamFactory(this, _inner.FileStream);
        _fileInfo = new VirtualFileInfoFactory(this, _inner.FileInfo);
    }

    public IDirectory Directory => _inner.Directory;
    public IDirectoryInfoFactory DirectoryInfo => _inner.DirectoryInfo;
    public IDriveInfoFactory DriveInfo => _inner.DriveInfo;
    public IFile File => _file;
    public IFileInfoFactory FileInfo => _fileInfo;
    public IFileStreamFactory FileStream => _fileStream;
    public IFileSystemWatcherFactory FileSystemWatcher => _inner.FileSystemWatcher;
    public IFileVersionInfoFactory FileVersionInfo => _inner.FileVersionInfo;
    public IPath Path => _inner.Path;

    public void SetBufferOverlay(string virtualPath, SpillableBuffer buffer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(virtualPath);
        ArgumentNullException.ThrowIfNull(buffer);

        var key = NormalizeKey(virtualPath);
        _overlays[key] = VirtualFileEntry.FromBuffer(buffer);
    }

    public void SetBytesOverlay(string virtualPath, ReadOnlyMemory<byte> bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(virtualPath);

        var key = NormalizeKey(virtualPath);
        _overlays[key] = VirtualFileEntry.FromBytes(bytes);
    }

    public void SetFileRedirect(string virtualPath, string backingFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(virtualPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(backingFilePath);

        var key = NormalizeKey(virtualPath);
        var backing = NormalizeKey(backingFilePath);
        _overlays[key] = VirtualFileEntry.FromFileRedirect(backing);
    }

    public bool RemoveOverlay(string virtualPath)
    {
        if (string.IsNullOrWhiteSpace(virtualPath))
        {
            return false;
        }

        return _overlays.TryRemove(NormalizeKey(virtualPath), out _);
    }

    public void ClearOverlays() => _overlays.Clear();

    public bool HasOverlay(string virtualPath)
        => !string.IsNullOrWhiteSpace(virtualPath) && _overlays.ContainsKey(NormalizeKey(virtualPath));

    internal bool TryGetOverlay(string? path, [NotNullWhen(true)] out VirtualFileEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            entry = null;
            return false;
        }

        var normalized = TryNormalizeKey(path);
        if (normalized is null)
        {
            entry = null;
            return false;
        }

        return _overlays.TryGetValue(normalized, out entry);
    }

    private static string NormalizeKey(string path)
        => System.IO.Path.GetFullPath(path.Trim());

    private static string? TryNormalizeKey(string path)
    {
        try
        {
            return System.IO.Path.GetFullPath(path.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal sealed class VirtualFileEntry
    {
        private readonly SpillableBuffer? _buffer;
        private readonly ReadOnlyMemory<byte> _bytes;
        private readonly string? _redirectPath;
        private readonly DateTime _timestampUtc = DateTime.UtcNow;

        private VirtualFileEntry(SpillableBuffer? buffer, ReadOnlyMemory<byte> bytes, string? redirectPath)
        {
            _buffer = buffer;
            _bytes = bytes;
            _redirectPath = redirectPath;
        }

        public static VirtualFileEntry FromBuffer(SpillableBuffer buffer) => new(buffer, default, null);
        public static VirtualFileEntry FromBytes(ReadOnlyMemory<byte> bytes) => new(null, bytes, null);
        public static VirtualFileEntry FromFileRedirect(string backingFilePath) => new(null, default, backingFilePath);

        public bool Exists => _redirectPath is null || System.IO.File.Exists(_redirectPath);

        public long Length
        {
            get
            {
                if (_buffer is not null)
                {
                    return _buffer.Length;
                }

                if (_redirectPath is not null)
                {
                    return new System.IO.FileInfo(_redirectPath).Length;
                }

                return _bytes.Length;
            }
        }

        public DateTime LastWriteTimeUtc
            => _redirectPath is not null && System.IO.File.Exists(_redirectPath)
                ? System.IO.File.GetLastWriteTimeUtc(_redirectPath)
                : _timestampUtc;

        public FileSystemStream OpenReadStream(string logicalPath)
        {
            Stream innerStream;
            if (_buffer is not null)
            {
                innerStream = _buffer.OpenReadStream();
            }
            else if (_redirectPath is not null)
            {
                innerStream = new FileStream(
                    _redirectPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 65_536,
                    FileOptions.SequentialScan);
            }
            else if (MemoryMarshal.TryGetArray(_bytes, out var segment) && segment.Array is not null)
            {
                innerStream = new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false);
            }
            else
            {
                innerStream = new MemoryStream(_bytes.ToArray(), writable: false);
            }

            return new VirtualFileSystemStream(innerStream, logicalPath);
        }

        public byte[] ReadAllBytes()
        {
            if (_redirectPath is not null)
            {
                return System.IO.File.ReadAllBytes(_redirectPath);
            }

            if (_buffer is not null)
            {
                if (_buffer.TryGetInMemoryBytes(out var mem))
                {
                    return mem.ToArray();
                }

                using var stream = _buffer.OpenReadStream();
                using var ms = new MemoryStream(checked((int)_buffer.Length));
                stream.CopyTo(ms);
                return ms.ToArray();
            }

            return _bytes.ToArray();
        }
    }

    private sealed class VirtualFileSystemStream : FileSystemStream
    {
        public VirtualFileSystemStream(Stream inner, string path)
            : base(inner, path, isAsync: false)
        {
        }
    }

    private sealed class VirtualFile : FileWrapper
    {
        private readonly VirtualPluginFileSystem _owner;
        private readonly IFile _innerFile;

        public VirtualFile(VirtualPluginFileSystem owner, IFile innerFile)
            : base(owner)
        {
            _owner = owner;
            _innerFile = innerFile;
        }

        public override bool Exists([NotNullWhen(true)] string? path)
            => _owner.TryGetOverlay(path, out var entry)
                ? entry.Exists
                : _innerFile.Exists(path);

        public override FileSystemStream OpenRead(string path)
            => _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFile.OpenRead(path);

        public override FileSystemStream Open(string path, FileMode mode)
            => IsReadOnlyOpen(mode, FileAccess.Read) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFile.Open(path, mode);

        public override FileSystemStream Open(string path, FileMode mode, FileAccess access)
            => IsReadOnlyOpen(mode, access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFile.Open(path, mode, access);

        public override FileSystemStream Open(string path, FileMode mode, FileAccess access, FileShare share)
            => IsReadOnlyOpen(mode, access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFile.Open(path, mode, access, share);

        public override FileSystemStream Open(string path, FileStreamOptions options)
            => options is not null && IsReadOnlyOpen(options.Mode, options.Access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFile.Open(path, options!);

        public override byte[] ReadAllBytes(string path)
            => _owner.TryGetOverlay(path, out var entry)
                ? entry.ReadAllBytes()
                : _innerFile.ReadAllBytes(path);

        public override Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
        {
            if (_owner.TryGetOverlay(path, out var entry))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(entry.ReadAllBytes());
            }

            return _innerFile.ReadAllBytesAsync(path, cancellationToken);
        }

        public override DateTime GetLastWriteTimeUtc(string path)
            => _owner.TryGetOverlay(path, out var entry)
                ? entry.LastWriteTimeUtc
                : _innerFile.GetLastWriteTimeUtc(path);

        internal static bool IsReadOnlyOpen(FileMode mode, FileAccess access)
            => mode is FileMode.Open or FileMode.OpenOrCreate
                && access == FileAccess.Read;
    }

    private sealed class VirtualFileStreamFactory : IFileStreamFactory
    {
        private readonly VirtualPluginFileSystem _owner;
        private readonly IFileStreamFactory _innerFactory;

        public VirtualFileStreamFactory(VirtualPluginFileSystem owner, IFileStreamFactory innerFactory)
        {
            _owner = owner;
            _innerFactory = innerFactory;
        }

        public IFileSystem FileSystem => _owner;

        public FileSystemStream New(SafeFileHandle handle, FileAccess access)
            => _innerFactory.New(handle, access);

        public FileSystemStream New(SafeFileHandle handle, FileAccess access, int bufferSize)
            => _innerFactory.New(handle, access, bufferSize);

        public FileSystemStream New(SafeFileHandle handle, FileAccess access, int bufferSize, bool isAsync)
            => _innerFactory.New(handle, access, bufferSize, isAsync);

        public FileSystemStream New(string path, FileMode mode)
            => VirtualFile.IsReadOnlyOpen(mode, FileAccess.Read) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFactory.New(path, mode);

        public FileSystemStream New(string path, FileMode mode, FileAccess access)
            => VirtualFile.IsReadOnlyOpen(mode, access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFactory.New(path, mode, access);

        public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share)
            => VirtualFile.IsReadOnlyOpen(mode, access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFactory.New(path, mode, access, share);

        public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize)
            => VirtualFile.IsReadOnlyOpen(mode, access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFactory.New(path, mode, access, share, bufferSize);

        public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, bool useAsync)
            => VirtualFile.IsReadOnlyOpen(mode, access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFactory.New(path, mode, access, share, bufferSize, useAsync);

        public FileSystemStream New(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize, FileOptions options)
            => VirtualFile.IsReadOnlyOpen(mode, access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFactory.New(path, mode, access, share, bufferSize, options);

        public FileSystemStream New(string path, FileStreamOptions options)
            => options is not null && VirtualFile.IsReadOnlyOpen(options.Mode, options.Access) && _owner.TryGetOverlay(path, out var entry)
                ? entry.OpenReadStream(path)
                : _innerFactory.New(path, options!);

        public FileSystemStream Wrap(FileStream fileStream)
            => _innerFactory.Wrap(fileStream);
    }

    private sealed class VirtualFileInfoFactory : IFileInfoFactory
    {
        private readonly VirtualPluginFileSystem _owner;
        private readonly IFileInfoFactory _innerFactory;

        public VirtualFileInfoFactory(VirtualPluginFileSystem owner, IFileInfoFactory innerFactory)
        {
            _owner = owner;
            _innerFactory = innerFactory;
        }

        public IFileSystem FileSystem => _owner;

        public IFileInfo New(string fileName)
        {
            if (_owner.TryGetOverlay(fileName, out var entry))
            {
                return new VirtualFileInfo(_owner, new System.IO.FileInfo(fileName), entry, fileName);
            }

            return _innerFactory.New(fileName);
        }

        [return: NotNullIfNotNull(nameof(fileInfo))]
        public IFileInfo? Wrap(FileInfo? fileInfo)
            => fileInfo is not null && _owner.TryGetOverlay(fileInfo.FullName, out var entry)
                ? new VirtualFileInfo(_owner, fileInfo, entry, fileInfo.FullName)
                : _innerFactory.Wrap(fileInfo);
    }

    private sealed class VirtualFileInfo : FileInfoWrapper
    {
        private readonly VirtualFileEntry _entry;
        private readonly string _logicalPath;

        public VirtualFileInfo(
            VirtualPluginFileSystem owner,
            System.IO.FileInfo backingInfo,
            VirtualFileEntry entry,
            string logicalPath)
            : base(owner, backingInfo)
        {
            _entry = entry;
            _logicalPath = logicalPath;
        }

        public override bool Exists => _entry.Exists;
        public override long Length => _entry.Length;
        public override DateTime LastWriteTimeUtc => _entry.LastWriteTimeUtc;
        public override FileSystemStream OpenRead() => _entry.OpenReadStream(_logicalPath);

        public override FileSystemStream Open(FileMode mode)
            => VirtualFile.IsReadOnlyOpen(mode, FileAccess.Read)
                ? _entry.OpenReadStream(_logicalPath)
                : base.Open(mode);

        public override FileSystemStream Open(FileMode mode, FileAccess access)
            => VirtualFile.IsReadOnlyOpen(mode, access)
                ? _entry.OpenReadStream(_logicalPath)
                : base.Open(mode, access);

        public override FileSystemStream Open(FileMode mode, FileAccess access, FileShare share)
            => VirtualFile.IsReadOnlyOpen(mode, access)
                ? _entry.OpenReadStream(_logicalPath)
                : base.Open(mode, access, share);

        public override FileSystemStream Open(FileStreamOptions options)
            => options is not null && VirtualFile.IsReadOnlyOpen(options.Mode, options.Access)
                ? _entry.OpenReadStream(_logicalPath)
                : base.Open(options!);
    }
}
