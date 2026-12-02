using System.Diagnostics.CodeAnalysis;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Consumer-facing registry of all supported Target Games and their pure metadata descriptors.
/// </summary>
public interface IGameRegistry
{
    IReadOnlyCollection<TargetGame> SupportedGames { get; }
    IReadOnlyList<ITargetGameDescriptor> Descriptors { get; }
    bool IsSupported(TargetGame game);
    ITargetGameDescriptor GetDescriptor(TargetGame game);
    bool TryGetDescriptor(TargetGame game, [NotNullWhen(true)] out ITargetGameDescriptor? descriptor);
}
