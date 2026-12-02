using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AutoQACNative.Core.Engine;

/// <summary>
/// Scaffolded ICleaningEngine composition seam. Full multi-pass QAC orchestration
/// is implemented in a subsequent slice (#27).
/// </summary>
internal sealed class CleaningEngine : ICleaningEngine
{
    private readonly IGameAdapterRegistry _adapterRegistry;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CleaningEngineOptions _options;
    private readonly ILogger<CleaningEngine> _logger;
    private int _isRunning;
    private int _warmupStarted;

    public CleaningEngine(
        IGameAdapterRegistry adapterRegistry,
        IServiceScopeFactory scopeFactory,
        CleaningEngineOptions options,
        ILogger<CleaningEngine>? logger = null)
    {
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? NullLogger<CleaningEngine>.Instance;
    }

    public bool IsRunning => Volatile.Read(ref _isRunning) != 0;

    public void TriggerBackgroundWarmup()
    {
        if (Interlocked.Exchange(ref _warmupStarted, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            foreach (var game in _adapterRegistry.SupportedGames)
            {
                if (_adapterRegistry.TryGetAdapter(game, out var adapter))
                {
                    adapter.Warmup();
                }
            }
        });
    }

    public Task<CleaningRunReport> ExecuteAsync(
        CleaningQueueRequest request,
        IProgress<CleaningProgressEvent>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
        {
            throw new InvalidOperationException("A Cleaning Queue run is already in progress.");
        }

        try
        {
            _ = _adapterRegistry.GetAdapter(request.TargetGame);
            using var scope = _scopeFactory.CreateScope();
            _logger.LogDebug(
                "CleaningEngine scaffold invoked for {TargetGame} with {PluginCount} plugins (options ceiling: {Ceiling}).",
                request.TargetGame,
                request.Plugins.Count,
                _options.MasterCacheSoftCeilingBytes);

            throw new NotSupportedException(
                "Full Quick Auto Clean execution is not yet implemented in this solution scaffold.");
        }
        finally
        {
            Volatile.Write(ref _isRunning, 0);
        }
    }
}
