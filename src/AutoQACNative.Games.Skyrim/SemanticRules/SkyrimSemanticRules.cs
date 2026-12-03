using AutoQACNative.Core.Adapters.SemanticComparison;

namespace AutoQACNative.Games.Skyrim.SemanticRules;

/// <summary>
/// Declarative, compile-time-checked TES5Edit Quick Auto Clean (QAC) semantic ITM rule
/// catalog for Skyrim Special Edition / Anniversary Edition (<c>gmSSE</c>).
/// </summary>
public static class SkyrimSemanticRules
{
    private static readonly Lazy<ISemanticRuleRegistry> LazyInstance =
        new(CreateRegistry, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Cached immutable rule registry instance shared across Skyrim SE/AE comparator instances.
    /// </summary>
    public static ISemanticRuleRegistry Instance => LazyInstance.Value;

    /// <summary>
    /// Builds a fresh immutable <see cref="ISemanticRuleRegistry"/> containing all audited
    /// Skyrim SE/AE semantic ITM comparison rules.
    /// </summary>
    public static ISemanticRuleRegistry CreateRegistry()
    {
        var builder = new SemanticRuleRegistryBuilder();
        RegisterAll(builder);
        return builder.Build();
    }

    /// <summary>
    /// Registers every Skyrim SE/AE semantic comparison rule module onto <paramref name="builder"/>.
    /// </summary>
    public static void RegisterAll(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Rule module wiring points (populated as sibling rule modules merge):
        // SkyrimSortedArrayAndPriorityRules.Register(builder);
        // SkyrimFloatColorAndUnusedRules.Register(builder);
        // SkyrimVisibilityFlagAndStringRules.Register(builder);
        // SkyrimNormalizationAndWorkaroundRules.Register(builder);
    }
}
