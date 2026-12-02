using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Adapters;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace AutoQACNative.Games.Skyrim;

/// <summary>
/// Skyrim SE/AE Mutagen-typed cleaning adapter scaffold. Full semantic ITM rules and
/// 12-signature UDR repair are implemented in #28.
/// </summary>
internal sealed class SkyrimCleaningAdapter : IGameCleaningAdapter
{
    private readonly SkyrimTargetGameDescriptor _descriptor;

    public SkyrimCleaningAdapter(SkyrimTargetGameDescriptor descriptor)
    {
        _descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
    }

    public TargetGame Game => TargetGame.SkyrimSE;
    public ITargetGameDescriptor Descriptor => _descriptor;
    public GameRelease DefaultGameRelease => GameRelease.SkyrimSE;

    public void Warmup() => Mutagen.Bethesda.Plugins.Warmup.Init();

    public IModDisposeGetter OpenMasterOverlay(
        ModPath modPath,
        BinaryReadParameters? parameters = null)
        => SkyrimMod.CreateFromBinaryOverlay(modPath, SkyrimRelease.SkyrimSE, parameters);

    public ILinkCache CreateLinkCache(IModGetter mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        if (mod is not ISkyrimModGetter skyrimMod)
        {
            throw new ArgumentException(
                $"Expected an {nameof(ISkyrimModGetter)} instance but received '{mod.GetType().FullName}'.",
                nameof(mod));
        }

        return skyrimMod.ToImmutableLinkCache();
    }

    public bool IsSemanticItm(
        IMajorRecordGetter targetRecord,
        IReadOnlyList<IMajorRecordGetter> masterOverrideChain,
        ILinkCache scopedLinkCache)
        => throw new NotSupportedException("Skyrim SE/AE semantic ITM comparison is implemented in #28.");

    public UdrRepairOutcome TryRepairUdr(
        IMajorRecordGetter deletedRecord,
        IMajorRecordGetter winningMasterRecord,
        ILinkCache scopedLinkCache,
        out ReadOnlyMemory<byte> serializedRecordBytes)
    {
        serializedRecordBytes = ReadOnlyMemory<byte>.Empty;
        throw new NotSupportedException("Skyrim SE/AE UDR repair is implemented in #28.");
    }
}
