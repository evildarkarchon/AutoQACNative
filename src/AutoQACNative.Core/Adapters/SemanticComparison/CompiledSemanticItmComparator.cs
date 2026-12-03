using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Compiled expression-tree semantic property-graph ITM comparator implementing full TES5Edit
/// Quick Auto Clean (QAC) multi-Master chain semantics, header-flag masking, <c>PartialForm</c>
/// inheritance, <c>GMST</c>/<c>DFOB</c> EditorID chaining, and optional dual-side candidate-ITM
/// <c>ThrowOnUnknown = true</c> validation.
/// </summary>
public sealed class CompiledSemanticItmComparator : ISemanticItmComparator
{
    private readonly CompiledSemanticWalkerFactory _walkerFactory;
    private readonly ICandidateItmUnknownSubrecordValidator? _unknownSubrecordValidator;

    public CompiledSemanticItmComparator(
        ISemanticRuleRegistry rules,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null)
    {
        Rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _unknownSubrecordValidator = unknownSubrecordValidator;
        _walkerFactory = new CompiledSemanticWalkerFactory(rules);
    }

    public ISemanticRuleRegistry Rules { get; }
    public int CompiledTypeCount => _walkerFactory.CompiledTypeCount;

    public SemanticItmEvaluationResult Evaluate(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache? scopedLinkCache = null,
        bool isInjected = false)
    {
        ArgumentNullException.ThrowIfNull(targetRecord);
        ArgumentNullException.ThrowIfNull(masterOverrideChain);

        var masterEntries = new SemanticChainEntry[masterOverrideChain.Count];
        for (var i = 0; i < masterOverrideChain.Count; i++)
        {
            masterEntries[i] = new SemanticChainEntry(masterOverrideChain[i]);
        }

        return Evaluate(
            new SemanticChainEntry(targetRecord),
            masterEntries,
            scopedLinkCache,
            isInjectedOverride: isInjected);
    }

    public SemanticItmEvaluationResult Evaluate(
        SemanticChainEntry target,
        IReadOnlyList<SemanticChainEntry> masterOverrideChain,
        ILinkCache? scopedLinkCache = null,
        bool? isInjectedOverride = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(target.Record);
        ArgumentNullException.ThrowIfNull(masterOverrideChain);

        if (masterOverrideChain.Count == 0)
        {
            return new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: SemanticConflictAll.OnlyOne,
                ConflictThis: SemanticConflictThis.OnlyOne,
                Reason: SemanticItmDecisionReason.SingleRecordOnly);
        }

        var targetGetterType = CompiledSemanticWalkerFactory.ResolveCanonicalGetterType(target.Record);
        var plan = _walkerFactory.GetOrCompilePlan(targetGetterType);
        var recordRule = plan.RecordRule;

        if (recordRule.NeverItm)
        {
            return new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: SemanticConflictAll.OnlyOne,
                ConflictThis: SemanticConflictThis.OnlyOne,
                Reason: SemanticItmDecisionReason.ProtectedRecordType);
        }

        var originatingEntry = masterOverrideChain[0];
        var isInjected = isInjectedOverride
            ?? (!recordRule.UseEditorIdChaining
                && !originatingEntry.SourceModKey.IsNull
                && originatingEntry.SourceModKey != target.Record.FormKey.ModKey);

        if (isInjected)
        {
            return new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: SemanticConflictAll.ConflictCritical,
                ConflictThis: SemanticConflictThis.ConflictWins,
                Reason: SemanticItmDecisionReason.InjectedRecord);
        }

        var totalCount = masterOverrideChain.Count + 1;
        var allRecords = new IMajorRecordGetter[totalCount];
        var objectSlots = new CompiledObjectSlot[totalCount];
        var typeMismatch = false;

        for (var i = 0; i < masterOverrideChain.Count; i++)
        {
            var entry = masterOverrideChain[i];
            ArgumentNullException.ThrowIfNull(entry);
            ArgumentNullException.ThrowIfNull(entry.Record);

            allRecords[i] = entry.Record;
            if (CompiledSemanticWalkerFactory.ResolveCanonicalGetterType(entry.Record) != targetGetterType)
            {
                typeMismatch = true;
            }

            objectSlots[i] = BuildTopLevelSlot(entry, scopedLinkCache, recordRule.SupportsPartialForm);
        }

        allRecords[totalCount - 1] = target.Record;
        objectSlots[totalCount - 1] = BuildTopLevelSlot(target, scopedLinkCache, recordRule.SupportsPartialForm);

        if (typeMismatch)
        {
            return new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: SemanticConflictAll.ConflictCritical,
                ConflictThis: SemanticConflictThis.ConflictWins,
                Reason: SemanticItmDecisionReason.MismatchedRecordType);
        }

        // Baseline: signature matches across the chain, so Target starts at IdenticalToMaster.
        var aggregate = new SemanticChainAggregate(
            SemanticConflictAll.NoConflict,
            SemanticConflictThis.IdenticalToMaster);

        // 1. Compare FormKey (cpBenign on GMST/DFOB EditorID-keyed chains, cpCritical on standard records).
        var formKeysMatch = CompareFormKeys(allRecords, recordRule.UseEditorIdChaining, ref aggregate);

        // 2. Compare major-record header flags via dedicated comparator (universal Compressed ignore,
        //    PartialForm ignore on eligible types, per-record aFlagsToIgnore, Deleted/PartialForm suppression).
        RecordHeaderFlagComparator.CompareHeaderFlags(
            allRecords,
            recordRule,
            plan.CompiledDontShowHeaderFlagsSelector,
            ref aggregate);

        // 3. Compare compiled property graph across full transitive Master chain.
        plan.CompareChain(objectSlots, inheritedOptionalAndMissing: false, ref aggregate);

        // 4. Classify ITM candidate vs. preserved override / ITPO / conflict.
        var isCandidateItm = aggregate.TargetConflictThis == SemanticConflictThis.IdenticalToMaster
            || (recordRule.AllowBenignConflictRemoval && aggregate.TargetConflictThis == SemanticConflictThis.ConflictBenign);

        if (!isCandidateItm)
        {
            var reason = ClassifyNonItmReason(
                aggregate.TargetConflictThis,
                masterOverrideChain.Count,
                recordRule.UseEditorIdChaining,
                formKeysMatch);

            return new SemanticItmEvaluationResult(
                IsItm: false,
                ConflictAll: aggregate.ConflictAll,
                ConflictThis: aggregate.TargetConflictThis,
                Reason: reason);
        }

        // 5. Dual-side candidate-ITM ThrowOnUnknown = true binary validation (target + Master slices).
        if (_unknownSubrecordValidator is not null)
        {
            var slices = CollectValidationSlices(target, masterOverrideChain);
            if (slices is not null)
            {
                var validation = _unknownSubrecordValidator.Validate(target.Record, slices);
                if (!validation.IsSafeToRemove)
                {
                    var demoteReason = validation.Warning?.Category == Domain.CleaningWarningCategory.UnknownSubrecordPreserved
                        ? SemanticItmDecisionReason.UnknownSubrecordPreserved
                        : SemanticItmDecisionReason.RecordParseErrorPreserved;

                    return new SemanticItmEvaluationResult(
                        IsItm: false,
                        ConflictAll: aggregate.ConflictAll,
                        ConflictThis: aggregate.TargetConflictThis,
                        Reason: demoteReason,
                        Warning: validation.Warning);
                }
            }
        }

        var itmReason = aggregate.TargetConflictThis == SemanticConflictThis.ConflictBenign
            ? SemanticItmDecisionReason.BenignConflictRemovable
            : SemanticItmDecisionReason.IdenticalToOriginatingMaster;

        return new SemanticItmEvaluationResult(
            IsItm: true,
            ConflictAll: aggregate.ConflictAll,
            ConflictThis: aggregate.TargetConflictThis,
            Reason: itmReason);
    }

    private static CompiledObjectSlot BuildTopLevelSlot(
        SemanticChainEntry entry,
        ILinkCache? scopedLinkCache,
        bool supportsPartialForm)
    {
        var isPartial = supportsPartialForm
            && (unchecked((uint)entry.Record.MajorRecordFlagsRaw) & RecordHeaderFlagComparator.PartialFormFlagMask) != 0;

        var context = new SemanticEvaluationContext(
            entry.SourceModKey,
            entry.MasterReferences,
            scopedLinkCache,
            entry.Record,
            entry.ValidationSlice,
            entry.ParentRecord);

        return new CompiledObjectSlot(
            Instance: entry.Record,
            Context: context,
            IsDontShow: false,
            IsPartialFormRecord: isPartial,
            IsInheritedPartialFormMissing: false,
            InheritedPriority: null);
    }

    private static bool CompareFormKeys(
        ReadOnlySpan<IMajorRecordGetter> records,
        bool useEditorIdChaining,
        ref SemanticChainAggregate aggregate)
    {
        var count = records.Length;
        var firstKey = records[0].FormKey;
        var allMatch = true;
        for (var i = 1; i < count; i++)
        {
            if (records[i].FormKey != firstKey)
            {
                allMatch = false;
                break;
            }
        }

        if (allMatch)
        {
            return true;
        }

        var priority = useEditorIdChaining
            ? SemanticConflictPriority.Benign
            : SemanticConflictPriority.Critical;

        SemanticLeafSlotBuffer keySlotBuffer = default;
        Span<SemanticLeafSlot> keySlots = count <= SemanticLeafSlotBuffer.Capacity
            ? ((Span<SemanticLeafSlot>)keySlotBuffer)[..count]
            : new SemanticLeafSlot[count];
        for (var i = 0; i < count; i++)
        {
            keySlots[i] = new SemanticLeafSlot(
                IsPresent: true,
                CanonicalKey: SemanticValueNormalizers.FormatFormKey(records[i].FormKey),
                SlotPriority: priority);
        }

        var (fkAll, fkTarget) = SemanticChainConflictEvaluator.EvaluateLeaf(keySlots);
        aggregate.Merge(fkAll, fkTarget);
        return false;
    }

    private static SemanticItmDecisionReason ClassifyNonItmReason(
        SemanticConflictThis targetConflictThis,
        int masterChainLength,
        bool useEditorIdChaining,
        bool formKeysMatch)
    {
        if (targetConflictThis == SemanticConflictThis.IdenticalToMasterWinsConflict)
        {
            return SemanticItmDecisionReason.RevertingOverridePreserved;
        }

        if (targetConflictThis == SemanticConflictThis.ConflictBenign && useEditorIdChaining && !formKeysMatch)
        {
            return SemanticItmDecisionReason.DifferentFormIdBenignPreserved;
        }

        if (targetConflictThis == SemanticConflictThis.Override && masterChainLength >= 2)
        {
            return SemanticItmDecisionReason.ItpoPreserved;
        }

        return SemanticItmDecisionReason.ConflictPreserved;
    }

    private static List<RawRecordValidationSlice>? CollectValidationSlices(
        SemanticChainEntry target,
        IReadOnlyList<SemanticChainEntry> masterOverrideChain)
    {
        List<RawRecordValidationSlice>? slices = null;

        if (target.ValidationSlice is not null)
        {
            slices ??= new List<RawRecordValidationSlice>(masterOverrideChain.Count + 1);
            slices.Add(target.ValidationSlice);
        }

        for (var i = 0; i < masterOverrideChain.Count; i++)
        {
            if (masterOverrideChain[i].ValidationSlice is { } masterSlice)
            {
                slices ??= new List<RawRecordValidationSlice>(masterOverrideChain.Count + 1);
                slices.Add(masterSlice);
            }
        }

        return slices;
    }
}

/// <summary>
/// Default DI factory constructing <see cref="CompiledSemanticItmComparator"/> instances wired to
/// <see cref="ICandidateItmUnknownSubrecordValidator"/>.
/// </summary>
internal sealed class CompiledSemanticItmComparatorFactory : ISemanticItmComparatorFactory
{
    private readonly ICandidateItmUnknownSubrecordValidator _defaultValidator;

    public CompiledSemanticItmComparatorFactory(ICandidateItmUnknownSubrecordValidator defaultValidator)
    {
        _defaultValidator = defaultValidator ?? throw new ArgumentNullException(nameof(defaultValidator));
    }

    public ISemanticItmComparator Create(
        ISemanticRuleRegistry rules,
        ICandidateItmUnknownSubrecordValidator? unknownSubrecordValidator = null)
        => new CompiledSemanticItmComparator(rules, unknownSubrecordValidator ?? _defaultValidator);
}
