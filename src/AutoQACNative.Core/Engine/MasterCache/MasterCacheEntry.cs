using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins.Utility;
using Mutagen.Bethesda.Strings;
using Noggog;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Per-Master reusable cache bundle (ADR-0006): encapsulates a Master's <see cref="IModDisposeGetter"/>
/// overlay, single-mod <c>ImmutableModLinkCache</c>, lazy per-TopLevelGrupType compact raw-slice
/// offset tables, optional lazy <see cref="IStringsFolderLookup"/>, and O(1) deterministic memory
/// accounting as a single disposable unit.
/// </summary>
public sealed class MasterCacheEntry : IScopedMasterEntry, IDisposable
{
    private readonly IFileSystem _fileSystem;
    private readonly Action<long>? _onMemoryDelta;
    private readonly HashSet<RecordType> _touchedTopLevelGrups = [];
    private readonly Dictionary<RecordType, Dictionary<FormKey, MasterRawRecordSliceLocation>> _rawSliceIndices = [];
    private readonly object _syncLock = new();

    private IStringsFolderLookup? _stringsLookup;
    private bool _stringsLookupInitialized;
    private long _estimatedMemoryBytes;
    private int _disposed;

    public MasterCacheEntry(
        PluginKey masterKey,
        string filePath,
        IFileSystem fileSystem,
        IModDisposeGetter modOverlay,
        ILinkCache singleModLinkCache,
        MasterFileHeaderInfo headerInfo,
        Action<long>? onMemoryDelta = null,
        long? initialEstimatedMemoryBytes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        ModOverlay = modOverlay ?? throw new ArgumentNullException(nameof(modOverlay));
        SingleModLinkCache = singleModLinkCache ?? throw new ArgumentNullException(nameof(singleModLinkCache));
        HeaderInfo = headerInfo ?? throw new ArgumentNullException(nameof(headerInfo));

        MasterKey = masterKey;
        FilePath = filePath;
        _onMemoryDelta = onMemoryDelta;

        var initialEstimate = initialEstimatedMemoryBytes
            ?? checked(
                MasterCachePolicyDefaults.BaseEntryOverheadBytes
                + headerInfo.Tes4TotalLength
                + (headerInfo.TopLevelGrupsByType.Count * 128L));

        _estimatedMemoryBytes = Math.Max(0L, initialEstimate);
    }

    public PluginKey MasterKey { get; }
    public ModKey ModKey => HeaderInfo.ModKey;
    public string FilePath { get; }
    public GameRelease Release => HeaderInfo.Release;
    public GameCategory GameCategory => HeaderInfo.Release.ToCategory();
    public IModDisposeGetter ModOverlay { get; }
    IModGetter IScopedMasterEntry.ModOverlay => ModOverlay;
    public ILinkCache SingleModLinkCache { get; }
    public MasterFileHeaderInfo HeaderInfo { get; }
    public IReadOnlySeparatedMasterPackage MasterReferences => HeaderInfo.MasterReferences;
    public float? ModHeaderVersion => HeaderInfo.ModHeaderVersion;

    public long EstimatedMemoryBytes => Volatile.Read(ref _estimatedMemoryBytes);
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Number of top-level GRUP raw-slice indices currently materialized on this Master entry.
    /// </summary>
    public int BuiltRawSliceGrupCount
    {
        get
        {
            lock (_syncLock)
            {
                return _rawSliceIndices.Count;
            }
        }
    }

    public void NotifyTypeTouched(Type queryType)
    {
        ArgumentNullException.ThrowIfNull(queryType);
        if (IsDisposed)
        {
            return;
        }

        var topLevelGrups = GameRecordTypeResolver.GetTopLevelGrupsForType(GameCategory, queryType);
        if (topLevelGrups.Count == 0)
        {
            return;
        }

        long delta = 0;
        lock (_syncLock)
        {
            if (IsDisposed)
            {
                return;
            }

            for (var i = 0; i < topLevelGrups.Count; i++)
            {
                var grup = topLevelGrups[i];
                if (_touchedTopLevelGrups.Add(grup))
                {
                    var grupBytes = HeaderInfo.GetTopLevelGrupByteSize(grup);
                    if (grupBytes > 0)
                    {
                        delta += (long)Math.Ceiling(grupBytes * MasterCachePolicyDefaults.GrupMemoryOverheadFactor);
                    }
                }
            }

            if (delta > 0)
            {
                _estimatedMemoryBytes += delta;
            }
        }

        if (delta > 0)
        {
            _onMemoryDelta?.Invoke(delta);
        }
    }

    public IStringsFolderLookup? GetOrCreateStringsLookup()
    {
        ThrowIfDisposed();

        if (!ModOverlay.UsingLocalization)
        {
            return null;
        }

        long delta = 0;
        IStringsFolderLookup? result;
        lock (_syncLock)
        {
            ThrowIfDisposed();
            if (_stringsLookupInitialized)
            {
                return _stringsLookup;
            }

            var dataDir = _fileSystem.Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(dataDir))
            {
                try
                {
                    _stringsLookup = StringsFolderLookupOverlay.TypicalFactory(
                        Release,
                        ModKey,
                        new DirectoryPath(dataDir),
                        instructions: null,
                        fileSystem: _fileSystem);

                    delta = EstimateLooseStringsBytes(dataDir);
                    if (delta > 0)
                    {
                        _estimatedMemoryBytes += delta;
                    }
                }
                catch
                {
                    // Missing/unreadable strings tables degrade gracefully via OptionalStringsKeyGetter fallback.
                    _stringsLookup = null;
                }
            }

            _stringsLookupInitialized = true;
            result = _stringsLookup;
        }

        if (delta > 0)
        {
            _onMemoryDelta?.Invoke(delta);
        }

        return result;
    }

    public bool TryFindRecordTypeByHeaderScan(
        FormKey formKey,
        IReadOnlySet<RecordType>? skipTopLevelGrups,
        out RecordType recordType)
    {
        ThrowIfDisposed();

        // Fast check across already-built compact raw-slice tables before touching disk stream.
        lock (_syncLock)
        {
            foreach (var (_, table) in _rawSliceIndices)
            {
                if (table.TryGetValue(formKey, out var cachedLoc))
                {
                    recordType = cachedLoc.RecordType;
                    return true;
                }
            }
        }

        if (!_fileSystem.File.Exists(FilePath))
        {
            recordType = default;
            return false;
        }

        using var stream = _fileSystem.File.OpenRead(FilePath);
        if (MasterTopLevelGrupScanner.TryFindRecordHeaderInSingleMaster(
            stream,
            HeaderInfo,
            formKey,
            out var location,
            skipTopLevelGrups))
        {
            recordType = location.RecordType;
            return true;
        }

        recordType = default;
        return false;
    }

    /// <summary>
    /// Lazily indexes strictly the requested <paramref name="topLevelGrupType"/> (if not already cached)
    /// and slices the raw un-decompressed bytes for <paramref name="formKey"/> into a complete
    /// <see cref="RawRecordValidationSlice"/> ready for <c>NAVM</c> materialization or dual-side
    /// candidate-ITM <c>ThrowOnUnknown = true</c> validation.
    /// </summary>
    public bool TryReadRawRecordSlice(
        FormKey formKey,
        RecordType topLevelGrupType,
        ILinkCache? scopedLinkCache,
        ValidationSliceRole role,
        [NotNullWhen(true)] out RawRecordValidationSlice? slice,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        var index = GetOrBuildRawSliceIndex(topLevelGrupType, cancellationToken);
        if (!index.TryGetValue(formKey, out var location))
        {
            slice = default;
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();

        ReadOnlyMemory<byte> rawBytes;
        using (var stream = _fileSystem.File.OpenRead(FilePath))
        {
            rawBytes = MasterTopLevelGrupScanner.ReadRawRecordBytes(stream, location);
        }

        var stringsLookup = GetOrCreateStringsLookup();
        var recordInfoCache = new RecordTypeInfoCacheReader(
            () => OpenMutagenReadStream(scopedLinkCache, stringsLookup),
            ModKey,
            scopedLinkCache);

        slice = new RawRecordValidationSlice(
            SourceModKey: ModKey,
            RawRecordBytes: rawBytes,
            Release: Release,
            MasterReferences: MasterReferences,
            ScopedLinkCache: scopedLinkCache,
            StringsLookup: stringsLookup,
            RecordInfoCache: recordInfoCache,
            ModHeaderVersion: ModHeaderVersion,
            InWorldspace: location.InWorldspace,
            SliceRole: role);
        return true;
    }

    private Dictionary<FormKey, MasterRawRecordSliceLocation> GetOrBuildRawSliceIndex(
        RecordType topLevelGrupType,
        CancellationToken cancellationToken)
    {
        lock (_syncLock)
        {
            ThrowIfDisposed();
            if (_rawSliceIndices.TryGetValue(topLevelGrupType, out var existing))
            {
                return existing;
            }
        }

        Dictionary<FormKey, MasterRawRecordSliceLocation> built;
        if (!_fileSystem.File.Exists(FilePath))
        {
            built = new Dictionary<FormKey, MasterRawRecordSliceLocation>(0);
        }
        else
        {
            using var stream = _fileSystem.File.OpenRead(FilePath);
            built = MasterTopLevelGrupScanner.ScanTopLevelGrupRecords(
                stream,
                HeaderInfo,
                topLevelGrupType,
                cancellationToken);
        }

        long delta = 0;
        lock (_syncLock)
        {
            ThrowIfDisposed();
            if (_rawSliceIndices.TryGetValue(topLevelGrupType, out var raced))
            {
                return raced;
            }

            _rawSliceIndices[topLevelGrupType] = built;
            if (built.Count > 0)
            {
                delta = checked(built.Count * MasterCachePolicyDefaults.EstimatedBytesPerRawSliceEntry);
                _estimatedMemoryBytes += delta;
            }
        }

        if (delta > 0)
        {
            _onMemoryDelta?.Invoke(delta);
        }

        return built;
    }

    private IMutagenReadStream OpenMutagenReadStream(
        ILinkCache? scopedLinkCache,
        IStringsFolderLookup? stringsLookup)
    {
        var constants = GameConstants.Get(Release);
        var meta = new ParsingMeta(constants, ModKey, MasterReferences)
        {
            LinkCache = scopedLinkCache,
            StringsLookup = stringsLookup,
            ModHeaderVersion = ModHeaderVersion,
            FileSystem = _fileSystem
        };

        var fileStream = _fileSystem.File.OpenRead(FilePath);
        return new MutagenBinaryReadStream(fileStream, meta, dispose: true);
    }

    private long EstimateLooseStringsBytes(string dataDir)
    {
        var stringsDir = _fileSystem.Path.Combine(dataDir, "Strings");
        if (!_fileSystem.Directory.Exists(stringsDir))
        {
            return 0;
        }

        long total = 0;
        var prefix = ModKey.Name + "_";
        foreach (var path in _fileSystem.Directory.EnumerateFiles(stringsDir))
        {
            var fileName = _fileSystem.Path.GetFileName(path);
            if (!fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (fileName.EndsWith(".strings", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".dlstrings", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".ilstrings", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    total += _fileSystem.FileInfo.New(path).Length;
                }
                catch
                {
                    // Ignore transient file-stat errors for accounting estimate.
                }
            }
        }

        return total;
    }

    private void ThrowIfDisposed()
    {
        if (IsDisposed)
        {
            throw new ObjectDisposedException(nameof(MasterCacheEntry), $"Master cache entry for '{MasterKey.FileName}' has been disposed.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        lock (_syncLock)
        {
            _rawSliceIndices.Clear();
            _touchedTopLevelGrups.Clear();
            _stringsLookup = null;
        }

        try
        {
            SingleModLinkCache.Dispose();
        }
        finally
        {
            ModOverlay.Dispose();
        }
    }
}
