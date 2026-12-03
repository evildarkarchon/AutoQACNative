using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Core.Adapters.SemanticComparison;

/// <summary>
/// Dedicated major-record header-flag comparator (<c>TES5Edit/Core/wbInterface.pas:19224-19245</c>
/// + ADR-0005 universal <c>Compressed</c> bit 18 ignore).
/// </summary>
internal static class RecordHeaderFlagComparator
{
    public const int DeletedBitIndex = 5;
    public const int PartialFormBitIndex = 14;
    public const int CompressedBitIndex = 18;

    public const uint DeletedFlagMask = 1u << DeletedBitIndex;         // 0x0000_0020
    public const uint PartialFormFlagMask = 1u << PartialFormBitIndex; // 0x0000_4000
    public const uint CompressedFlagMask = 1u << CompressedBitIndex;   // 0x0004_0000

    public static Func<IMajorRecordGetter, uint>? CompileDontShowFlagsSelector(Delegate? selector)
        => CompiledSemanticWalkerFactory.CompileSingleArgDelegate<IMajorRecordGetter, uint>(selector);

    public static void CompareHeaderFlags(
        ReadOnlySpan<IMajorRecordGetter> chain,
        SemanticRecordRule recordRule,
        Func<IMajorRecordGetter, uint>? compiledDontShowSelector,
        ref SemanticChainAggregate aggregate)
    {
        var count = chain.Length;
        if (count < 2)
        {
            return;
        }

        // ADR-0005: Ignore Compressed (0x40000) universally; ignore PartialForm (0x4000) on eligible types;
        // also ignore any per-record aFlagsToIgnore mask.
        var staticIgnoreMask = CompressedFlagMask
            | recordRule.IgnoredHeaderFlagsMask
            | (recordRule.SupportsPartialForm ? PartialFormFlagMask : 0u);

        Span<uint> rawFlags = count <= 32 ? stackalloc uint[count] : new uint[count];
        Span<uint> dontShowMasks = count <= 32 ? stackalloc uint[count] : new uint[count];
        Span<bool> suppressOtherBits = count <= 32 ? stackalloc bool[count] : new bool[count];

        uint anyBitSet = 0;
        uint allBitsSet = uint.MaxValue;
        uint anyDontShow = 0;

        for (var i = 0; i < count; i++)
        {
            var flags = unchecked((uint)chain[i].MajorRecordFlagsRaw);
            rawFlags[i] = flags;
            anyBitSet |= flags;
            allBitsSet &= flags;

            var dsMask = compiledDontShowSelector is not null ? compiledDontShowSelector(chain[i]) : 0u;
            dontShowMasks[i] = dsMask;
            anyDontShow |= dsMask;

            var isDeleted = (flags & DeletedFlagMask) != 0;
            var isPartial = recordRule.SupportsPartialForm && (flags & PartialFormFlagMask) != 0;
            suppressOtherBits[i] = isDeleted || isPartial;
        }

        // Only bits that differ across the chain (or have conditional DontShow) can affect conflict outcome.
        var differingOrConditionalBits = ((anyBitSet ^ allBitsSet) | anyDontShow) & ~staticIgnoreMask;
        if (differingOrConditionalBits == 0)
        {
            return;
        }

        SemanticLeafSlotBuffer bitSlotBuffer = default;
        Span<SemanticLeafSlot> bitSlots = count <= SemanticLeafSlotBuffer.Capacity
            ? ((Span<SemanticLeafSlot>)bitSlotBuffer)[..count]
            : new SemanticLeafSlot[count];

        for (var bit = 0; bit < 32; bit++)
        {
            var bitMask = 1u << bit;
            if ((differingOrConditionalBits & bitMask) == 0)
            {
                continue;
            }

            var isDeletedOrPartialBit = bit == DeletedBitIndex || bit == PartialFormBitIndex;
            for (var i = 0; i < count; i++)
            {
                var isSet = (rawFlags[i] & bitMask) != 0;
                var isDontShow = (dontShowMasks[i] & bitMask) != 0;
                var isSuppressed = !isDeletedOrPartialBit && suppressOtherBits[i];

                bitSlots[i] = new SemanticLeafSlot(
                    IsPresent: true,
                    CanonicalKey: isSet ? "1" : "0",
                    IsDontShow: isDontShow,
                    SlotPriority: isSuppressed ? SemanticConflictPriority.Ignore : SemanticConflictPriority.Normal);
            }

            var (bitAll, bitTarget) = SemanticChainConflictEvaluator.EvaluateLeaf(
                bitSlots,
                isOptionalAndMissing: false);

            aggregate.Merge(bitAll, bitTarget);
        }
    }
}
