using System.Collections.Concurrent;
using System.Collections.Frozen;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Builds an immutable, compile-time-checked <see cref="ISemanticRuleRegistry"/> for a Target Game.
/// </summary>
public sealed class SemanticRuleRegistryBuilder
{
    private readonly Dictionary<Type, MutableRecordRuleEntry> _entries = [];

    public SemanticRuleRegistryBuilder ForRecord<TRecord>(Action<RuleBuilder<TRecord>> configure)
        where TRecord : class
    {
        ArgumentNullException.ThrowIfNull(configure);

        var type = typeof(TRecord);
        if (!_entries.TryGetValue(type, out var entry))
        {
            entry = new MutableRecordRuleEntry();
            _entries[type] = entry;
        }

        configure(new RuleBuilder<TRecord>(entry));
        return this;
    }

    public ISemanticRuleRegistry Build()
    {
        var recordRules = new Dictionary<Type, SemanticRecordRule>(_entries.Count);
        var propertyRules = new Dictionary<Type, FrozenDictionary<string, SemanticPropertyRule>>(_entries.Count);

        foreach (var (type, entry) in _entries)
        {
            recordRules[type] = entry.ToImmutableRecordRule();
            propertyRules[type] = entry.ToImmutablePropertyRules();
        }

        return new SemanticRuleRegistry(
            recordRules.ToFrozenDictionary(),
            propertyRules.ToFrozenDictionary());
    }
}

internal sealed class SemanticRuleRegistry : ISemanticRuleRegistry
{
    private readonly FrozenDictionary<Type, SemanticRecordRule> _directRecordRules;
    private readonly FrozenDictionary<Type, FrozenDictionary<string, SemanticPropertyRule>> _directPropertyRules;
    private readonly ConcurrentDictionary<Type, SemanticRecordRule> _resolvedRecordRuleCache = new();
    private readonly ConcurrentDictionary<(Type GetterType, string PropertyName), SemanticPropertyRule> _resolvedPropertyRuleCache = new();
    private readonly ConcurrentDictionary<Type, Type[]> _typeHierarchyCache = new();

    public SemanticRuleRegistry(
        FrozenDictionary<Type, SemanticRecordRule> directRecordRules,
        FrozenDictionary<Type, FrozenDictionary<string, SemanticPropertyRule>> directPropertyRules)
    {
        _directRecordRules = directRecordRules;
        _directPropertyRules = directPropertyRules;
    }

    public SemanticRecordRule GetRecordRule(Type getterType)
    {
        ArgumentNullException.ThrowIfNull(getterType);
        return _resolvedRecordRuleCache.GetOrAdd(getterType, ComputeEffectiveRecordRule);
    }

    public SemanticPropertyRule GetPropertyRule(Type getterType, string propertyName)
    {
        ArgumentNullException.ThrowIfNull(getterType);
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        return _resolvedPropertyRuleCache.GetOrAdd((getterType, propertyName), key => ComputeEffectivePropertyRule(key.GetterType, key.PropertyName));
    }

    private SemanticRecordRule ComputeEffectiveRecordRule(Type getterType)
    {
        var hierarchy = GetOrderedTypeHierarchy(getterType);
        var effective = SemanticRecordRule.Default;
        var matchedAny = false;

        foreach (var candidate in hierarchy)
        {
            if (_directRecordRules.TryGetValue(candidate, out var rule))
            {
                effective = matchedAny ? SemanticRecordRule.Merge(effective, rule) : rule;
                matchedAny = true;
            }
        }

        return effective;
    }

    private SemanticPropertyRule ComputeEffectivePropertyRule(Type getterType, string propertyName)
    {
        var hierarchy = GetOrderedTypeHierarchy(getterType);
        var effective = SemanticPropertyRule.Default;
        var matchedAny = false;

        foreach (var candidate in hierarchy)
        {
            if (_directPropertyRules.TryGetValue(candidate, out var propMap)
                && propMap.TryGetValue(propertyName, out var rule))
            {
                effective = matchedAny ? SemanticPropertyRule.Merge(effective, rule) : rule;
                matchedAny = true;
            }
        }

        return effective;
    }

    /// <summary>
    /// Returns base-to-most-specific ordering of <paramref name="type"/> and its base types/interfaces,
    /// so rules registered on more-specific interfaces consistently override base-interface rules.
    /// </summary>
    private Type[] GetOrderedTypeHierarchy(Type type)
        => _typeHierarchyCache.GetOrAdd(type, static t =>
        {
            var candidates = new List<Type>();

            // Collect interfaces ordered by number of inherited interfaces (least specific first)
            var interfaces = t.GetInterfaces();
            Array.Sort(interfaces, static (a, b) =>
            {
                var depthCompare = a.GetInterfaces().Length.CompareTo(b.GetInterfaces().Length);
                if (depthCompare != 0)
                {
                    return depthCompare;
                }

                return string.CompareOrdinal(a.FullName, b.FullName);
            });
            candidates.AddRange(interfaces);

            // Base classes from least specific to most specific
            var baseClasses = new List<Type>();
            for (var current = t.BaseType; current is not null && current != typeof(object); current = current.BaseType)
            {
                baseClasses.Add(current);
            }

            baseClasses.Reverse();
            candidates.AddRange(baseClasses);

            // Exact type last (highest precedence)
            candidates.Add(t);
            return candidates.ToArray();
        });
}
