using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Registry;

internal sealed class TargetGameRegistryMap<TItem> where TItem : class
{
    private readonly Dictionary<TargetGame, TItem> _items;
    private readonly string _registrationTypeName;

    public TargetGameRegistryMap(
        IEnumerable<TItem> items,
        Func<TItem, TargetGame> keySelector,
        string registrationTypeName)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(keySelector);

        _registrationTypeName = registrationTypeName;
        var map = new Dictionary<TargetGame, TItem>();
        var ordered = new List<TItem>();

        foreach (var item in items)
        {
            ArgumentNullException.ThrowIfNull(item);

            var game = keySelector(item);
            if (!map.TryAdd(game, item))
            {
                throw new InvalidOperationException(
                    $"Duplicate {registrationTypeName} registration detected for TargetGame '{game}'.");
            }

            ordered.Add(item);
        }

        _items = map;
        Items = ordered.AsReadOnly();
        SupportedGames = ordered.Select(keySelector).ToArray();
    }

    public IReadOnlyCollection<TargetGame> SupportedGames { get; }
    public IReadOnlyList<TItem> Items { get; }

    public bool IsSupported(TargetGame game) => _items.ContainsKey(game);

    public TItem GetRequired(TargetGame game)
    {
        if (_items.TryGetValue(game, out var item))
        {
            return item;
        }

        throw new KeyNotFoundException($"No {_registrationTypeName} is registered for TargetGame '{game}'.");
    }

    public bool TryGet(TargetGame game, [NotNullWhen(true)] out TItem? item)
        => _items.TryGetValue(game, out item);
}
