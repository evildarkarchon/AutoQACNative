using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Abstractions;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Adapters.MasterCache;
using AutoQACNative.Core.Adapters.SemanticComparison;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Analysis;
using Mutagen.Bethesda.Plugins.Binary.Headers;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

namespace AutoQACNative.Core.Tests.Engine;

/// <summary>
/// Isolated temporary workspace & DI harness for testing <see cref="ICleaningEngine"/>
/// against real Skyrim SE binary plugins, real framing/patching/commit/backup/skip-list
/// subsystems, and a deterministic <see cref="TimeProvider"/>.
/// </summary>
internal sealed class CleaningEngineTestHarness : IDisposable
{
    public string RootDir { get; }
    public string DataDir { get; }
    public string ConfigDir { get; }
    public string CacheDir { get; }
    public string BackupDir { get; }
    public string TempDir { get; }
    public string AltOutputDir { get; }

    public TestAppPaths AppPaths { get; }
    public ManualTimeProvider TimeProvider { get; } = new();
    public TestSkyrimCleaningAdapter Adapter { get; }
    public TrackingMasterRunCacheFactory MasterCacheFactory { get; }

    public CleaningEngineTestHarness()
    {
        RootDir = Path.Combine(Path.GetTempPath(), $"AutoQACNative_EngineTests_{Guid.NewGuid():N}");
        DataDir = Path.Combine(RootDir, "Data");
        ConfigDir = Path.Combine(RootDir, "Config");
        CacheDir = Path.Combine(RootDir, "Cache");
        BackupDir = Path.Combine(RootDir, "Backups");
        TempDir = Path.Combine(RootDir, "Temp");
        AltOutputDir = Path.Combine(RootDir, "AltOutput");

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(BackupDir);
        Directory.CreateDirectory(TempDir);
        Directory.CreateDirectory(AltOutputDir);

        AppPaths = new TestAppPaths(ConfigDir, CacheDir, BackupDir, TempDir);
        Adapter = new TestSkyrimCleaningAdapter(new SkyrimTargetGameDescriptor());
        MasterCacheFactory = new TrackingMasterRunCacheFactory();
    }

    public ServiceProvider BuildServiceProvider(
        Action<IServiceCollection>? configure = null,
        CleaningEngineOptions? engineOptions = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAppPaths>(AppPaths);
        services.AddSingleton<TimeProvider>(TimeProvider);
        services.AddSingleton<ITargetGameDescriptor>(Adapter.Descriptor);
        services.AddSingleton<IGameCleaningAdapter>(Adapter);
        services.AddSingleton<IMasterRunCacheFactory>(MasterCacheFactory);
        services.AddAutoQACCore(engineOptions);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public string WriteMod(SkyrimMod mod)
    {
        var path = Path.Combine(DataDir, mod.ModKey.FileName);
        if (mod.ModHeader.MasterReferences.Count > 0)
        {
            mod.WriteToBinary(path, new BinaryWriteParameters
            {
                MastersListContent = MastersListContentOption.NoCheck
            });
        }
        else
        {
            mod.WriteToBinary(path);
        }

        return path;
    }

    public string WriteRawPlugin(string fileName, byte[] bytes)
    {
        var path = Path.Combine(DataDir, fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public static byte[] SerializeSinglePlacedObject(PlacedObject placedObject, ModKey targetModKey, IReadOnlyList<ModKey> masters)
    {
        // Build a minimal single-record mod containing the placed object and extract its exact major-record bytes.
        var tempMod = new SkyrimMod(targetModKey, SkyrimRelease.SkyrimSE);
        foreach (var master in masters)
        {
            tempMod.ModHeader.MasterReferences.Add(new MasterReference { Master = master });
        }

        var cellBlock = new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock };
        var subBlock = new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock };
        var cell = new Cell(new FormKey(targetModKey, 0x000900), SkyrimRelease.SkyrimSE);
        placedObject.IsCompressed = false;
        cell.Temporary.Add(placedObject);
        subBlock.Cells.Add(cell);
        cellBlock.SubBlocks.Add(subBlock);
        tempMod.Cells.Records.Add(cellBlock);

        using var ms = new MemoryStream();
        tempMod.WriteToBinary(ms, new BinaryWriteParameters
        {
            MastersListContent = MastersListContentOption.NoCheck
        });
        var bytes = ms.ToArray();

        ms.Position = 0;
        var constants = GameConstants.Get(GameRelease.SkyrimSE);
        var headerFrame = new ModHeaderFrame(constants, bytes);
        var collection = headerFrame.ToMasterReferenceCollection(targetModKey);
        var pkg = SeparatedMasterPackage.Factory(GameRelease.SkyrimSE, targetModKey, headerFrame.MasterStyle, collection, null);
        using var mStream = new MutagenBinaryReadStream(ms, new ParsingMeta(constants, targetModKey, pkg), dispose: false);
        var locations = RecordLocator.GetLocations(mStream, interest: null);

        foreach (var loc in locations.ListedRecords.Values)
        {
            if (loc.FormKey == placedObject.FormKey && loc.Record == new RecordType("REFR"))
            {
                var start = checked((int)loc.Location.Min);
                var len = checked((int)(loc.Location.Max - loc.Location.Min + 1));
                var slice = new byte[len];
                Buffer.BlockCopy(bytes, start, slice, 0, len);
                return slice;
            }
        }

        throw new InvalidOperationException($"Could not locate serialized REFR {placedObject.FormKey}.");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootDir))
            {
                Directory.Delete(RootDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}

internal sealed class TestAppPaths(string configDir, string cacheDir, string backupDir, string tempDir) : IAppPaths
{
    public string AppBaseDirectory { get; } = AppContext.BaseDirectory;
    public string AppConfigRoot { get; } = configDir;
    public AppConfigRootSource ConfigRootSource => AppConfigRootSource.CliArgument;
    public bool IsPortable => false;

    public string SettingsFilePath { get; } = Path.Combine(configDir, "settings.json");
    public string SkipListFilePath { get; } = Path.Combine(configDir, "skiplist.json");
    public string LogsDirectory { get; } = Path.Combine(cacheDir, "logs");
    public string ReportsDirectory { get; } = Path.Combine(configDir, "reports");
    public string BackupsDirectory { get; } = backupDir;
    public string LootCacheDirectory { get; } = Path.Combine(cacheDir, "loot");
    public string TempRunsRootDirectory { get; } = Path.Combine(tempDir, "runs");

    public string GetBundledAssetPath(string relativePath)
        => Path.Combine(AppBaseDirectory, relativePath);

    public string GetTargetGameReportsDirectory(TargetGame game)
        => Path.Combine(ReportsDirectory, game.ToString());

    public string GetTargetGameBackupsDirectory(TargetGame game)
        => Path.Combine(BackupsDirectory, game.ToString());

    public string GetRunSpillDirectory(int processId, string runId)
        => Path.Combine(TempRunsRootDirectory, $"{processId}_{runId}");
}

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private long _timestampTicks;

    public override DateTimeOffset GetUtcNow() => _utcNow;
    public override long GetTimestamp() => _timestampTicks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan delta)
    {
        _utcNow += delta;
        _timestampTicks += delta.Ticks;
    }
}

/// <summary>
/// Real Skyrim SE adapter wired with <see cref="CompiledSemanticItmComparator"/> and configurable hooks
/// for testing UDR repair, OOM injection, cancellation checkpoints, and multi-pass convergence.
/// </summary>
internal sealed class TestSkyrimCleaningAdapter : IGameCleaningAdapter
{
    private readonly ISemanticItmComparator _comparator;

    public int WarmupCallCount { get; private set; }
    public Action<IMajorRecordGetter>? OnEvaluatingItm { get; set; }
    public Func<IMajorRecordGetter, IMajorRecordGetter?, UdrRepairContext, (UdrRepairOutcome Outcome, ReadOnlyMemory<byte> Bytes)>? CustomUdrRepair { get; set; }

    public TestSkyrimCleaningAdapter(ITargetGameDescriptor descriptor)
    {
        Descriptor = descriptor;
        var builder = new SemanticRuleRegistryBuilder();
        builder.ForRecord<ICellGetter>(r => r.ExcludeChildGroups(
            static c => c.Temporary,
            static c => c.Persistent,
            static c => c.NavigationMeshes,
            static c => c.Landscape,
            static c => c.Timestamp,
            static c => c.PersistentTimestamp,
            static c => c.TemporaryTimestamp,
            static c => c.UnknownGroupData,
            static c => c.PersistentUnknownGroupData,
            static c => c.TemporaryUnknownGroupData));
        _comparator = new CompiledSemanticItmComparator(builder.Build());
    }

    public TargetGame Game => TargetGame.SkyrimSE;
    public ITargetGameDescriptor Descriptor { get; }
    public GameRelease DefaultGameRelease => GameRelease.SkyrimSE;

    public void Warmup()
    {
        WarmupCallCount++;
        Mutagen.Bethesda.Plugins.Warmup.Init();
    }

    public IModDisposeGetter OpenMasterOverlay(ModPath modPath, BinaryReadParameters? parameters = null)
        => SkyrimMod.CreateFromBinaryOverlay(modPath, SkyrimRelease.SkyrimSE, parameters);

    public ILinkCache CreateLinkCache(IModGetter mod)
        => ((ISkyrimModGetter)mod).ToImmutableLinkCache();

    public bool IsSemanticItm(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache scopedLinkCache)
        => _comparator.Evaluate(targetRecord, masterOverrideChain, scopedLinkCache).IsItm;

    public SemanticItmEvaluationResult EvaluateSemanticItm(
        SemanticChainEntry target,
        IReadOnlyList<SemanticChainEntry> masterOverrideChain,
        ILinkCache scopedLinkCache,
        bool? isInjectedOverride = null)
    {
        OnEvaluatingItm?.Invoke(target.Record);
        return _comparator.Evaluate(target, masterOverrideChain, scopedLinkCache, isInjectedOverride);
    }

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter winningMasterRecord,
        ILinkCache scopedLinkCache,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
        return new UdrRepairOutcome(UdrRepairStatus.NotApplicable);
    }

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter? winningMasterRecord,
        ILinkCache scopedLinkCache,
        UdrRepairContext context,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        if (CustomUdrRepair is not null)
        {
            var (outcome, bytes) = CustomUdrRepair(deletedRecord, winningMasterRecord, context);
            serializedRecordBytes = bytes;
            return outcome;
        }

        if (winningMasterRecord is null)
        {
            serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
            var identity = deletedRecord.FormKey.ToRecordIdentity(deletedRecord.Registration.Name, deletedRecord.EditorID);
            return new UdrRepairOutcome(
                UdrRepairStatus.SkippedWithWarning,
                new CleaningWarning(
                    CleaningWarningCategory.UnundeletableUdr,
                    $"No winning Master for {identity.DisplayLabel}.",
                    identity,
                    context.PassNumber));
        }

        if (winningMasterRecord is IPlacedObjectGetter masterRef)
        {
            var copy = masterRef.DeepCopy();
            copy.IsDeleted = false;
            copy.MajorRecordFlagsRaw |= 0x0000_0800; // Initially Disabled
            copy.IsCompressed = false;
            var masters = context.TargetMasterReferences.Raw.Masters.Select(static m => m.Master).ToArray();
            serializedRecordBytes = CleaningEngineTestHarness.SerializeSinglePlacedObject(copy, context.TargetModKey, masters);
            return new UdrRepairOutcome(UdrRepairStatus.Repaired);
        }

        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
        return new UdrRepairOutcome(UdrRepairStatus.NotApplicable);
    }
}

/// <summary>
/// Test <see cref="IMasterRunCacheFactory"/> that opens real Mutagen overlays via the engine's
/// <see cref="IFileSystem"/> while recording invalidations, skips, completions, and OOM flushes.
/// </summary>
internal sealed class TrackingMasterRunCacheFactory : IMasterRunCacheFactory
{
    public List<PluginKey> InvalidatedMasters { get; } = [];
    public List<int> CompletedExecutionIndices { get; } = [];
    public List<int> SkippedExecutionIndices { get; } = [];
    public int OomFlushCount { get; private set; }
    public int CompleteRunCount { get; private set; }
    public int DisposeCount { get; private set; }
    public CleaningEngineOptions? LastReceivedOptions { get; private set; }

    public IMasterRunCache CreateRunCache(
        IGameCleaningAdapter adapter,
        IFileSystem fileSystem,
        CleaningQueuePlan queuePlan,
        CleaningEngineOptions options,
        IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup = null,
        Func<PluginKey, string>? masterPathResolver = null,
        IReadOnlySet<PluginKey>? officialBaseMasters = null)
    {
        LastReceivedOptions = options;
        return new TrackingMasterRunCache(
            this,
            adapter,
            fileSystem,
            queuePlan,
            masterFlagsLookup,
            masterPathResolver);
    }

    private sealed class TrackingMasterRunCache : IMasterRunCache
    {
        private readonly TrackingMasterRunCacheFactory _tracker;
        private readonly IGameCleaningAdapter _adapter;
        private readonly IFileSystem _fileSystem;
        private readonly CleaningQueuePlan _queuePlan;
        private readonly IReadOnlyCache<IModMasterStyledGetter, ModKey>? _masterFlagsLookup;
        private readonly Func<PluginKey, string>? _masterPathResolver;
        private readonly Dictionary<PluginKey, CachedMaster> _cache = [];

        public TrackingMasterRunCache(
            TrackingMasterRunCacheFactory tracker,
            IGameCleaningAdapter adapter,
            IFileSystem fileSystem,
            CleaningQueuePlan queuePlan,
            IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup,
            Func<PluginKey, string>? masterPathResolver)
        {
            _tracker = tracker;
            _adapter = adapter;
            _fileSystem = fileSystem;
            _queuePlan = queuePlan;
            _masterFlagsLookup = masterFlagsLookup;
            _masterPathResolver = masterPathResolver;
        }

        public IPluginMasterScope AcquirePluginScope(
            int executionIndex,
            Action<PluginKey>? onLoadingMaster = null,
            CancellationToken cancellationToken = default)
        {
            var entry = _queuePlan.ExecutionOrder[executionIndex];
            var orderedMasters = entry.TransitiveMasterClosure.OrderedMasters.Select(static m => m.Plugin).ToArray();
            var overlays = new List<CachedMaster>(orderedMasters.Length);

            foreach (var masterEntry in entry.TransitiveMasterClosure.OrderedMasters)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_cache.TryGetValue(masterEntry.Plugin, out var cached))
                {
                    onLoadingMaster?.Invoke(masterEntry.Plugin);
                    var path = _masterPathResolver?.Invoke(masterEntry.Plugin) ?? masterEntry.FilePath;
                    var modKey = masterEntry.Plugin.ToModKey();
                    var overlay = _adapter.OpenMasterOverlay(
                        new ModPath(modKey, path),
                        new BinaryReadParameters
                        {
                            FileSystem = _fileSystem,
                            MasterFlagsLookup = _masterFlagsLookup
                        });
                    var linkCache = _adapter.CreateLinkCache(overlay);
                    var masterRefs = ReadMasterPackage(path, modKey, _adapter.DefaultGameRelease);
                    cached = new CachedMaster(masterEntry.Plugin, modKey, path, overlay, linkCache, masterRefs);
                    _cache[masterEntry.Plugin] = cached;
                }

                overlays.Add(cached);
            }

            ILinkCache scopedLinkCache = overlays
                .Select(static m => (ISkyrimModGetter)m.Overlay)
                .ToImmutableLinkCache();
            return new TestPluginMasterScope(executionIndex, orderedMasters, overlays, scopedLinkCache, _fileSystem, _adapter.DefaultGameRelease);
        }

        public void MarkPluginCompleted(int executionIndex) => _tracker.CompletedExecutionIndices.Add(executionIndex);
        public void MarkPluginSkipped(int executionIndex) => _tracker.SkippedExecutionIndices.Add(executionIndex);

        public void InvalidateMaster(PluginKey masterKey)
        {
            _tracker.InvalidatedMasters.Add(masterKey);
            if (_cache.Remove(masterKey, out var cached))
            {
                cached.Overlay.Dispose();
            }
        }

        public void FlushAllForOutOfMemoryRecovery()
        {
            _tracker.OomFlushCount++;
            DisposeAll();
        }

        public void CompleteRun()
        {
            _tracker.CompleteRunCount++;
            DisposeAll();
        }

        public MasterCacheStats GetStats()
            => new(_cache.Count, _cache.Count, 0, 1024 * 1024 * 1024L, 64, 0, 0, 0, 0, 0, _tracker.InvalidatedMasters.Count, _tracker.OomFlushCount, 0);

        public void Dispose()
        {
            _tracker.DisposeCount++;
            DisposeAll();
        }

        private void DisposeAll()
        {
            foreach (var cached in _cache.Values)
            {
                cached.Overlay.Dispose();
            }

            _cache.Clear();
        }

        private IReadOnlySeparatedMasterPackage ReadMasterPackage(string path, ModKey modKey, GameRelease release)
        {
            var constants = GameConstants.Get(release);
            using var stream = _fileSystem.File.OpenRead(path);
            var headerLen = constants.ModHeaderLength;
            var prefix = new byte[headerLen];
            stream.ReadExactly(prefix, 0, headerLen);
            var contentLen = BinaryPrimitives.ReadUInt32LittleEndian(prefix.AsSpan(4, 4));
            var tes4 = new byte[headerLen + contentLen];
            Buffer.BlockCopy(prefix, 0, tes4, 0, headerLen);
            if (contentLen > 0)
            {
                stream.ReadExactly(tes4, headerLen, checked((int)contentLen));
            }

            var header = new ModHeaderFrame(constants, tes4);
            return SeparatedMasterPackage.Factory(release, modKey, header.MasterStyle, header.ToMasterReferenceCollection(modKey), _masterFlagsLookup);
        }

        private sealed record CachedMaster(
            PluginKey Plugin,
            ModKey ModKey,
            string FilePath,
            IModDisposeGetter Overlay,
            ILinkCache LinkCache,
            IReadOnlySeparatedMasterPackage MasterReferences);

        private sealed class TestPluginMasterScope : IPluginMasterScope
        {
            private readonly Dictionary<PluginKey, CachedMaster> _byKey;
            private readonly IReadOnlyList<CachedMaster> _ordered;
            private readonly IFileSystem _fileSystem;
            private readonly GameRelease _release;

            public TestPluginMasterScope(
                int executionIndex,
                IReadOnlyList<PluginKey> orderedMasters,
                IReadOnlyList<CachedMaster> ordered,
                ILinkCache scopedLinkCache,
                IFileSystem fileSystem,
                GameRelease release)
            {
                ExecutionIndex = executionIndex;
                OrderedMasters = orderedMasters;
                _ordered = ordered;
                ScopedLinkCache = scopedLinkCache;
                _fileSystem = fileSystem;
                _release = release;
                _byKey = ordered.ToDictionary(static m => m.Plugin);
            }

            public int ExecutionIndex { get; }
            public ILinkCache ScopedLinkCache { get; }
            public IReadOnlyList<PluginKey> OrderedMasters { get; }

            public bool TryGetMasterOverlay(PluginKey masterKey, [NotNullWhen(true)] out IModGetter? overlay)
            {
                if (_byKey.TryGetValue(masterKey, out var cached))
                {
                    overlay = cached.Overlay;
                    return true;
                }

                overlay = null;
                return false;
            }

            public bool TryResolveMasterOverrideChain(
                FormKey formKey,
                Type recordType,
                out IReadOnlyList<MasterOverrideRecord> chain)
            {
                var list = new List<MasterOverrideRecord>();
                foreach (var master in _ordered)
                {
                    if (master.LinkCache.TryResolve(formKey, recordType, out var record))
                    {
                        list.Add(new MasterOverrideRecord(master.Plugin, master.ModKey, record, master.MasterReferences));
                    }
                }

                chain = list;
                return list.Count > 0;
            }

            public bool TryResolveMasterOverrideChainByEditorId(
                string editorId,
                Type recordType,
                out IReadOnlyList<MasterOverrideRecord> chain)
            {
                var list = new List<MasterOverrideRecord>();
                foreach (var master in _ordered)
                {
                    if (master.LinkCache.TryResolve(editorId, recordType, out var record))
                    {
                        list.Add(new MasterOverrideRecord(master.Plugin, master.ModKey, record, master.MasterReferences));
                    }
                }

                chain = list;
                return list.Count > 0;
            }

            public bool TryReadMasterRawRecordSlice(
                PluginKey masterKey,
                FormKey formKey,
                RecordType topLevelGrupType,
                [NotNullWhen(true)] out RawRecordValidationSlice? slice,
                ValidationSliceRole role = ValidationSliceRole.OriginatingMaster,
                CancellationToken cancellationToken = default)
            {
                if (!_byKey.TryGetValue(masterKey, out var master))
                {
                    slice = null;
                    return false;
                }

                var constants = GameConstants.Get(_release);
                using var stream = _fileSystem.File.OpenRead(master.FilePath);
                using var mStream = new MutagenBinaryReadStream(stream, new ParsingMeta(constants, master.ModKey, master.MasterReferences), dispose: false);
                var locs = RecordLocator.GetLocations(mStream, interest: null);
                var loc = locs.ListedRecords.Values.FirstOrDefault(v => v.FormKey == formKey);
                if (loc is null)
                {
                    slice = null;
                    return false;
                }

                var start = loc.Location.Min;
                var len = checked((int)(loc.Location.Max - loc.Location.Min + 1));
                var raw = new byte[len];
                stream.Seek(start, SeekOrigin.Begin);
                stream.ReadExactly(raw, 0, len);

                slice = new RawRecordValidationSlice(
                    SourceModKey: master.ModKey,
                    RawRecordBytes: raw,
                    Release: _release,
                    MasterReferences: master.MasterReferences,
                    ScopedLinkCache: ScopedLinkCache,
                    InWorldspace: topLevelGrupType == new RecordType("WRLD"),
                    SliceRole: role);
                return true;
            }

            public void Dispose()
            {
            }
        }
    }
}

internal sealed class SynchronousProgressRecorder : IProgress<CleaningProgressEvent>
{
    public List<CleaningProgressEvent> Events { get; } = [];
    public Action<CleaningProgressEvent>? OnReport { get; set; }

    public void Report(CleaningProgressEvent value)
    {
        Events.Add(value);
        OnReport?.Invoke(value);
    }
}
