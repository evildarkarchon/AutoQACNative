using System.IO.Abstractions;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Plugins.Records;
using Noggog;

namespace AutoQACNative.Core.Adapters.MasterCache;

/// <summary>
/// Default DI-friendly <see cref="IMasterRunCacheFactory"/> creating per-run <see cref="MasterRunCache"/>
/// instances with configurable probes for deterministic testing.
/// </summary>
public sealed class MasterRunCacheFactory : IMasterRunCacheFactory
{
    private readonly IMemoryStatusProbe _memoryProbe;
    private readonly ILohCompactionTrigger _lohTrigger;
    private readonly IMasterEntryOpener _entryOpener;
    private readonly ILoggerFactory? _loggerFactory;

    [ActivatorUtilitiesConstructor]
    public MasterRunCacheFactory(ILoggerFactory? loggerFactory = null)
        : this(
            SystemMemoryStatusProbe.Instance,
            SystemLohCompactionTrigger.Instance,
            MutagenMasterEntryOpener.Instance,
            loggerFactory)
    {
    }

    public MasterRunCacheFactory(
        IMemoryStatusProbe? memoryProbe,
        ILohCompactionTrigger? lohTrigger,
        IMasterEntryOpener? entryOpener = null,
        ILoggerFactory? loggerFactory = null)
    {
        _memoryProbe = memoryProbe ?? SystemMemoryStatusProbe.Instance;
        _lohTrigger = lohTrigger ?? SystemLohCompactionTrigger.Instance;
        _entryOpener = entryOpener ?? MutagenMasterEntryOpener.Instance;
        _loggerFactory = loggerFactory;
    }

    public IMasterRunCache CreateRunCache(
        IGameCleaningAdapter adapter,
        IFileSystem fileSystem,
        CleaningQueuePlan queuePlan,
        CleaningEngineOptions options,
        IReadOnlyCache<IModMasterStyledGetter, ModKey>? masterFlagsLookup = null,
        Func<PluginKey, string>? masterPathResolver = null,
        IReadOnlySet<PluginKey>? officialBaseMasters = null)
    {
        var logger = _loggerFactory?.CreateLogger<MasterRunCache>();
        return new MasterRunCache(
            adapter,
            fileSystem,
            queuePlan,
            options,
            masterFlagsLookup,
            masterPathResolver,
            officialBaseMasters,
            _memoryProbe,
            _lohTrigger,
            _entryOpener,
            logger);
    }
}
