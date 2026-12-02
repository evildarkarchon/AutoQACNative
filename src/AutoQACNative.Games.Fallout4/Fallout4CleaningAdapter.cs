using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;

namespace AutoQACNative.Games.Fallout4;

/// <summary>
/// Fallout 4 Mutagen-typed cleaning adapter scaffold. Full semantic ITM rules,
/// GroupType 10 QuestChildren safety, and 12-signature UDR repair are implemented in #29.
/// </summary>
internal sealed class Fallout4CleaningAdapter : IGameCleaningAdapter
{
    private readonly Fallout4TargetGameDescriptor _descriptor;

    public Fallout4CleaningAdapter(Fallout4TargetGameDescriptor descriptor)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
    }

    public TargetGame Game => TargetGame.Fallout4;
    public ITargetGameDescriptor Descriptor => _descriptor;
    public GameRelease DefaultGameRelease => GameRelease.Fallout4;

    public void Warmup() => Mutagen.Bethesda.Plugins.Warmup.Init();

    public IModDisposeGetter OpenMasterOverlay(
        ModPath modPath,
        BinaryReadParameters? parameters = null)
        => Fallout4Mod.CreateFromBinaryOverlay(modPath, Fallout4Release.Fallout4, parameters);

    public ILinkCache CreateLinkCache(IModGetter mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        if (mod is not IFallout4ModGetter fallout4Mod)
        {
            throw new ArgumentException(
                $"Expected an {nameof(IFallout4ModGetter)} instance but received '{mod.GetType().FullName}'.",
                nameof(mod));
        }

        return fallout4Mod.ToImmutableLinkCache();
    }

    public bool IsSemanticItm(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache scopedLinkCache)
        => throw new NotSupportedException("Fallout 4 semantic ITM comparison is implemented in #29.");

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter winningMasterRecord,
        ILinkCache scopedLinkCache,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
        throw new NotSupportedException("Fallout 4 UDR repair is implemented in #29.");
    }
}
