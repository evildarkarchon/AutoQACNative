using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Registry;

namespace AutoQACNative.Core.Adapters;

internal sealed class GameAdapterRegistry : IGameAdapterRegistry
{
    private readonly TargetGameRegistryMap<IGameCleaningAdapter> _map;

    public GameAdapterRegistry(IEnumerable<IGameCleaningAdapter> adapters)
    {
        _map = new TargetGameRegistryMap<IGameCleaningAdapter>(
            adapters,
            static a => a.Game,
            nameof(IGameCleaningAdapter));
    }

    public IReadOnlyCollection<TargetGame> SupportedGames => _map.SupportedGames;

    public bool IsSupported(TargetGame game) => _map.IsSupported(game);

    public IGameCleaningAdapter GetAdapter(TargetGame game) => _map.GetRequired(game);

    public bool TryGetAdapter(TargetGame game, [NotNullWhen(true)] out IGameCleaningAdapter? adapter)
        => _map.TryGet(game, out adapter);
}
