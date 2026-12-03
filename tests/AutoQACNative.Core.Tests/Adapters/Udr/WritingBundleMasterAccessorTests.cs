using AutoQACNative.Core.Adapters.Udr;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Streams;
using Mutagen.Bethesda.Plugins.Masters;
using Mutagen.Bethesda.Plugins.Meta;
using Mutagen.Bethesda.Plugins.Records;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters.Udr;

public sealed class WritingBundleMasterAccessorTests
{
    [Fact]
    public void SetAndGetSeparatedMasterPackage_BindsInternalMutagenPropertyViaUnsafeAccessor()
    {
        var skyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");
        var targetEsp = ModKey.FromNameAndExtension("TargetPatch.esp");
        var masters = new MasterReferenceCollection(targetEsp, [new MasterReference { Master = skyrimEsm }]);
        var package = SeparatedMasterPackage.Factory(
            GameRelease.SkyrimSE,
            targetEsp,
            MasterStyle.Full,
            masters,
            masterFlagLookup: null);

        var bundle = new WritingBundle(GameConstants.Get(GameRelease.SkyrimSE))
        {
            MasterReferences = masters
        };

        WritingBundleMasterAccessor.GetSeparatedMasterPackage(bundle).ShouldBeNull();

        WritingBundleMasterAccessor.SetSeparatedMasterPackage(bundle, package);

        WritingBundleMasterAccessor.GetSeparatedMasterPackage(bundle).ShouldBeSameAs(package);
    }
}
