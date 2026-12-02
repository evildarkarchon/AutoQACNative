using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Registry;

internal sealed class GameRegistry : IGameRegistry
{
    private readonly TargetGameRegistryMap<ITargetGameDescriptor> _map;

    public GameRegistry(IEnumerable<ITargetGameDescriptor> descriptors)
    {
        _map = new TargetGameRegistryMap<ITargetGameDescriptor>(
            descriptors,
            static d => d.Game,
            nameof(ITargetGameDescriptor));
    }

    public IReadOnlyCollection<TargetGame> SupportedGames => _map.SupportedGames;

    public IReadOnlyList<ITargetGameDescriptor> Descriptors => _map.Items;

    public bool IsSupported(TargetGame game) => _map.IsSupported(game);

    public ITargetGameDescriptor GetDescriptor(TargetGame game) => _map.GetRequired(game);

    public bool TryGetDescriptor(TargetGame game, [NotNullWhen(true)] out ITargetGameDescriptor? descriptor)
        => _map.TryGet(game, out descriptor);
}
