using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Compiled expression-tree semantic property-graph ITM comparator evaluating a target record
/// across its full loaded transitive Master override chain.
/// </summary>
public interface ISemanticItmComparator
{
    ISemanticRuleRegistry Rules { get; }

    /// <summary>
    /// Number of distinct Loqui getter interface types currently compiled and cached by this comparator.
    /// </summary>
    int CompiledTypeCount { get; }

    /// <summary>
    /// Evaluates <paramref name="target"/> against <paramref name="masterOverrideChain"/>
    /// (ordered <c>[OriginatingMaster, ...IntermediateMasters]</c>), optionally validating candidate ITMs
    /// on both target and Master raw binary slices with <c>ThrowOnUnknown = true</c>.
    /// </summary>
    SemanticItmEvaluationResult Evaluate(
        SemanticChainEntry target,
        IReadOnlyList<SemanticChainEntry> masterOverrideChain,
        ILinkCache? scopedLinkCache = null,
        bool? isInjectedOverride = null);

    /// <summary>
    /// Convenience overload comparing getter instances directly without raw binary slice validation.
    /// </summary>
    SemanticItmEvaluationResult Evaluate(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache? scopedLinkCache = null,
        bool isInjected = false);
}

/// <summary>
/// Factory producing cached compiled <see cref="ISemanticItmComparator"/> instances for per-game
/// <see cref="ISemanticRuleRegistry"/> definitions.
/// </summary>
public interface ISemanticItmComparatorFactory
{
    ISemanticItmComparator Create(
        ISemanticRuleRegistry rules,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null);
}
