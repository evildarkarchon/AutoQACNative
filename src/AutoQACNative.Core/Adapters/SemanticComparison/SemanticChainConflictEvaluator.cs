using System.Runtime.CompilerServices;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Stack-allocated fixed buffer for small Master chains (up to 16 Plugins) to avoid per-property
/// array allocations during compiled property-graph evaluation.
/// </summary>
[InlineArray(Capacity)]
internal struct SemanticLeafSlotBuffer
{
    public const int Capacity = 16;
    private SemanticLeafSlot _element0;
}

/// <summary>
/// Per-Plugin slot input into <see cref="SemanticChainConflictEvaluator"/> for a single
/// leaf property or flag bit across <c>[OriginatingMaster, ...IntermediateMasters, Target]</c>.
/// </summary>
internal readonly record struct SemanticLeafSlot(
    bool IsPresent,
    string? CanonicalKey,
    bool IsDontShow = false,
    bool IsPartialFormMissing = false,
    SemanticConflictPriority SlotPriority = SemanticConflictPriority.Normal,
    bool IsAllZero = false);

/// <summary>
/// Running conflict accumulator for a record across all evaluated properties and flag bits.
/// </summary>
internal struct SemanticChainAggregate
{
    public SemanticConflictAll ConflictAll;
    public SemanticConflictThis TargetConflictThis;

    public SemanticChainAggregate(SemanticConflictAll initialAll, SemanticConflictThis initialTarget)
    {
        ConflictAll = initialAll;
        TargetConflictThis = initialTarget;
    }

    public void Merge(SemanticConflictAll conflictAll, SemanticConflictThis targetConflictThis)
    {
        if (conflictAll > ConflictAll)
        {
            ConflictAll = conflictAll;
        }

        if (targetConflictThis > TargetConflictThis)
        {
            TargetConflictThis = targetConflictThis;
        }
    }
}

/// <summary>
/// Exact port of TES5Edit's <c>wbConflictLevelForNodeDatas</c> (<c>TES5Edit/Core/wbConflict.pas:412-706</c>)
/// over a full transitive Master override chain <c>[OriginatingMaster, ...IntermediateMasters, Target]</c>.
/// </summary>
internal static class SemanticChainConflictEvaluator
{
    // Exact port of TES5Edit/Core/wbConflict.pas:544, 552, 607, 619, 640:
    // both an absent subrecord and a present empty string ("") contribute "" to UniqueValues,
    // so optional present empty string (e.g. CELL\XNAM = "") compares identical to an absent subrecord.
    private const string AbsentSortKey = "";

    public static (SemanticConflictAll ConflictAll, SemanticConflictThis TargetConflictThis) EvaluateLeaf(
        ReadOnlySpan<SemanticLeafSlot> slots,
        bool isOptionalAndMissing = false)
    {
        var count = slots.Length;
        if (count == 0)
        {
            return (SemanticConflictAll.Unknown, SemanticConflictThis.Unknown);
        }

        var conflictThis = count <= 32
            ? stackalloc SemanticConflictThis[count]
            : new SemanticConflictThis[count];

        var activeCount = 0;
        var firstActiveIndex = -1;

        if (count == 1)
        {
            activeCount = 1;
            firstActiveIndex = 0;
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                if (slots[i].IsDontShow || slots[i].IsPartialFormMissing)
                {
                    conflictThis[i] = slots[i].IsPresent && slots[i].IsPartialFormMissing
                        ? SemanticConflictThis.Ignored
                        : SemanticConflictThis.NotDefined;
                }
                else
                {
                    activeCount++;
                    if (firstActiveIndex < 0)
                    {
                        firstActiveIndex = i;
                    }
                }
            }
        }

        if (activeCount == 0)
        {
            return (SemanticConflictAll.Unknown, conflictThis[count - 1]);
        }

        if (activeCount == 1)
        {
            var onlySlot = slots[firstActiveIndex];
            if (onlySlot.IsPresent && !onlySlot.IsDontShow)
            {
                conflictThis[firstActiveIndex] = onlySlot.SlotPriority == SemanticConflictPriority.Ignore
                    ? SemanticConflictThis.Ignored
                    : SemanticConflictThis.OnlyOne;
            }
            else
            {
                conflictThis[firstActiveIndex] = SemanticConflictThis.NotDefined;
            }

            return (SemanticConflictAll.OnlyOne, conflictThis[count - 1]);
        }

        var lastIndex = count - 1;
        while (lastIndex > 0 && !slots[lastIndex].IsPresent && slots[lastIndex].IsPartialFormMissing)
        {
            lastIndex--;
        }

        var firstIndex = firstActiveIndex;
        var masterPosition = 0;
        var foundAny = false;
        var priority = SemanticConflictPriority.Normal;

        for (var i = 0; i < count; i++)
        {
            if (slots[i].IsPresent && !slots[i].IsDontShow)
            {
                foundAny = true;
                priority = slots[i].SlotPriority;
                if (priority == SemanticConflictPriority.NormalIgnoreEmpty)
                {
                    firstIndex = i;
                    masterPosition = i;
                    for (var j = count - 1; j >= i; j--)
                    {
                        if (slots[j].IsPresent && !slots[j].IsDontShow)
                        {
                            lastIndex = j;
                            break;
                        }
                    }
                }

                for (var j = i + 1; j < count; j++)
                {
                    if (slots[j].IsPresent && !slots[j].IsDontShow && slots[j].SlotPriority > priority)
                    {
                        priority = slots[j].SlotPriority;
                    }
                }

                break;
            }
        }

        if (!foundAny)
        {
            return (SemanticConflictAll.NoConflict, SemanticConflictThis.NotDefined);
        }

        var firstNotIgnoredIndex = priority > SemanticConflictPriority.Ignore
            && (!slots[firstIndex].IsPresent || slots[firstIndex].IsDontShow || slots[firstIndex].SlotPriority == SemanticConflictPriority.Ignore)
                ? -1
                : firstIndex;

        var uniqueValues = new HashSet<string>(count, StringComparer.Ordinal);
        var overallConflictThis = SemanticConflictThis.Unknown;
        var hasEmptySlot = false;
        var allPresentAreZero = true;

        for (var i = 0; i < count; i++)
        {
            var slot = slots[i];
            var isEffectivePresent = slot.IsPresent && !slot.IsDontShow;
            SemanticConflictPriority thisPriority;

            // Per TES5Edit wbConflict.pas:532-553, a vnfDontShow slot has Element cleared to nil
            // without vnfIgnore, so when activeCount >= 2 it still contributes AbsentSortKey to
            // UniqueValues (preserving 3-mod Origin(DontShow) -> Inter(X) -> Target(X) ITPOs).
            if (isEffectivePresent)
            {
                if (!slot.IsAllZero)
                {
                    allPresentAreZero = false;
                }

                thisPriority = slot.SlotPriority;
                if (thisPriority != SemanticConflictPriority.Ignore)
                {
                    uniqueValues.Add(slot.CanonicalKey ?? string.Empty);
                }
            }
            else if (slot.IsPartialFormMissing)
            {
                thisPriority = SemanticConflictPriority.Ignore;
            }
            else
            {
                hasEmptySlot = true;
                thisPriority = priority;
                if (priority != SemanticConflictPriority.NormalIgnoreEmpty)
                {
                    uniqueValues.Add(AbsentSortKey);
                }
            }

            if (thisPriority == SemanticConflictPriority.NormalIgnoreEmpty && !isEffectivePresent)
            {
                conflictThis[i] = SemanticConflictThis.Ignored;
            }
            else if (thisPriority == SemanticConflictPriority.Ignore)
            {
                conflictThis[i] = SemanticConflictThis.Ignored;
            }
            else if (i == masterPosition)
            {
                conflictThis[i] = isEffectivePresent
                    ? SemanticConflictThis.Master
                    : SemanticConflictThis.Unknown;
            }
            else
            {
                var sameAsLast = (i == count - 1) || SlotsEqual(slot, slots[lastIndex]);
                var sameAsFirst = firstNotIgnoredIndex < 0
                    ? !isEffectivePresent
                    : SlotsEqual(slot, slots[firstNotIgnoredIndex]);

                // TES5Edit wbConflict.pas:579-586: cpBenignIfAdded (e.g. XLRL) forces SameAsFirst = true
                // and Priority = cpBenign when Master did not have the element and override adds it.
                if (!sameAsFirst
                    && thisPriority == SemanticConflictPriority.BenignIfAdded
                    && sameAsLast
                    && firstNotIgnoredIndex < 0)
                {
                    thisPriority = SemanticConflictPriority.Benign;
                    priority = SemanticConflictPriority.Benign;
                    sameAsFirst = true;
                }

                if (sameAsFirst)
                {
                    conflictThis[i] = SemanticConflictThis.IdenticalToMaster;
                }
                else if (sameAsLast)
                {
                    conflictThis[i] = SemanticConflictThis.ConflictWins;
                }
                else
                {
                    conflictThis[i] = SemanticConflictThis.ConflictLoses;
                }
            }

            if (thisPriority == SemanticConflictPriority.Benign
                && conflictThis[i] > SemanticConflictThis.ConflictBenign)
            {
                conflictThis[i] = SemanticConflictThis.ConflictBenign;
            }

            if (thisPriority == SemanticConflictPriority.Override
                && conflictThis[i] > SemanticConflictThis.Override)
            {
                conflictThis[i] = SemanticConflictThis.Override;
            }

            if (conflictThis[i] > overallConflictThis)
            {
                overallConflictThis = conflictThis[i];
            }
        }

        SemanticConflictAll result;
        if (uniqueValues.Count <= 1)
        {
            result = SemanticConflictAll.NoConflict;
        }
        else if (uniqueValues.Count == 2)
        {
            var firstSlot = slots[0];
            var compareSlot = slots[lastIndex];
            if (!SlotsEqual(firstSlot, compareSlot))
            {
                result = SemanticConflictAll.Override;
            }
            else if (uniqueValues.Contains(AbsentSortKey)
                && compareSlot.IsPresent
                && !compareSlot.IsDontShow
                && !string.IsNullOrEmpty(compareSlot.CanonicalKey))
            {
                result = SemanticConflictAll.Override;
            }
            else
            {
                result = SemanticConflictAll.Conflict;
            }
        }
        else
        {
            result = SemanticConflictAll.Conflict;
        }

        if (result > SemanticConflictAll.NoConflict)
        {
            switch (priority)
            {
                case SemanticConflictPriority.Benign:
                    result = SemanticConflictAll.ConflictBenign;
                    break;
                case SemanticConflictPriority.Override:
                    result = SemanticConflictAll.Override;
                    break;
                case SemanticConflictPriority.Critical:
                    var nonEmptyUniqueCount = uniqueValues.Count - (uniqueValues.Contains(AbsentSortKey) ? 1 : 0);
                    if (nonEmptyUniqueCount > 1)
                    {
                        result = SemanticConflictAll.ConflictCritical;
                    }

                    break;
            }
        }

        if (priority > SemanticConflictPriority.Benign
            && overallConflictThis > SemanticConflictThis.Override)
        {
            ref var targetStatus = ref conflictThis[count - 1];
            if (targetStatus < SemanticConflictThis.Override)
            {
                targetStatus = targetStatus == SemanticConflictThis.IdenticalToMaster
                    ? SemanticConflictThis.IdenticalToMasterWinsConflict
                    : SemanticConflictThis.ConflictWins;
            }
        }

        if (result is SemanticConflictAll.NoConflict or SemanticConflictAll.Override or SemanticConflictAll.Conflict)
        {
            for (var i = 0; i < count; i++)
            {
                if (conflictThis[i] == SemanticConflictThis.IdenticalToMaster)
                {
                    if (result is SemanticConflictAll.Override or SemanticConflictAll.Conflict && i == count - 1)
                    {
                        conflictThis[i] = SemanticConflictThis.IdenticalToMasterWinsConflict;
                    }
                }
                else if (conflictThis[i] == SemanticConflictThis.ConflictWins)
                {
                    if (result == SemanticConflictAll.NoConflict)
                    {
                        conflictThis[i] = SemanticConflictThis.IdenticalToMaster;
                    }
                    else if (result == SemanticConflictAll.Override)
                    {
                        conflictThis[i] = SemanticConflictThis.Override;
                    }
                }
            }
        }

        if (result < SemanticConflictAll.Conflict)
        {
            for (var i = 0; i < count; i++)
            {
                if (conflictThis[i] >= SemanticConflictThis.IdenticalToMasterWinsConflict)
                {
                    result = SemanticConflictAll.Conflict;
                    break;
                }
            }
        }

        // TES5Edit wbConflict.pas:679-700: esOptionalAndMissing all-zero downgrade.
        if (result > SemanticConflictAll.NoConflict
            && isOptionalAndMissing
            && hasEmptySlot
            && allPresentAreZero)
        {
            result = SemanticConflictAll.NoConflict;
            for (var i = 0; i < count; i++)
            {
                if (conflictThis[i] > SemanticConflictThis.IdenticalToMaster)
                {
                    conflictThis[i] = SemanticConflictThis.IdenticalToMaster;
                }
            }
        }

        return (result, conflictThis[count - 1]);
    }

    private static bool SlotsEqual(in SemanticLeafSlot a, in SemanticLeafSlot b)
    {
        var aPresent = a.IsPresent && !a.IsDontShow;
        var bPresent = b.IsPresent && !b.IsDontShow;
        if (aPresent != bPresent)
        {
            return false;
        }

        return !aPresent || string.Equals(a.CanonicalKey, b.CanonicalKey, StringComparison.Ordinal);
    }
}
