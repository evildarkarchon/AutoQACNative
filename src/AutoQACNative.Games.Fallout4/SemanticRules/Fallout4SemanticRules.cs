using AutoQACNative.Core.Adapters.SemanticComparison;

namespace AutoQACNative.Games.Fallout4.SemanticRules;

/// <summary>
/// Declarative, compile-time-checked TES5Edit Quick Auto Clean (QAC) semantic ITM rule
/// catalog for Fallout 4 (<c>gmFO4</c>).
/// </summary>
public static class Fallout4SemanticRules
{
    private static readonly Lazy<ISemanticRuleRegistry> LazyInstance =
        new(CreateRegistry, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Cached immutable rule registry instance shared across Fallout 4 comparator instances.
    /// </summary>
    public static ISemanticRuleRegistry Instance => LazyInstance.Value;

    /// <summary>
    /// Builds a fresh immutable <see cref="ISemanticRuleRegistry"/> containing all audited
    /// Fallout 4 semantic ITM comparison rules.
    /// </summary>
    public static ISemanticRuleRegistry CreateRegistry()
    {
        var builder = new SemanticRuleRegistryBuilder();
        RegisterAll(builder);
        return builder.Build();
    }

    /// <summary>
    /// Registers every Fallout 4 semantic comparison rule module onto <paramref name="builder"/>.
    /// </summary>
    public static void RegisterAll(SemanticRuleRegistryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        Fallout4SortedArrayAndPriorityRules.Register(builder);
        Fallout4FloatColorAndUnusedRules.Register(builder);
        Fallout4VisibilityFlagAndStringRules.Register(builder);
        Fallout4NormalizationAndWorkaroundRules.Register(builder);
    }
}
