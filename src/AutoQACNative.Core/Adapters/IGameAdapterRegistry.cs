using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Adapters;

/// <summary>
/// Adapter-layer registry mapping TargetGame identifiers to their Mutagen-typed IGameCleaningAdapter.
/// </summary>
public interface IGameAdapterRegistry
{
    IReadOnlyCollection<TargetGame> SupportedGames { get; }
    bool IsSupported(TargetGame game);
    IGameCleaningAdapter GetAdapter(TargetGame game);
    bool TryGetAdapter(TargetGame game, [NotNullWhen(true)] out IGameCleaningAdapter? adapter);
}
