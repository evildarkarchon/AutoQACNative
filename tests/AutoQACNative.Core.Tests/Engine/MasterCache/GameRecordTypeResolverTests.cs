using AutoQACNative.Core.Adapters.MasterCache;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Shouldly;
using Xunit;
using Fo4 = Mutagen.Bethesda.Fallout4;
using Skyrim = Mutagen.Bethesda.Skyrim;

namespace AutoQACNative.Core.Tests.Engine.MasterCache;

public sealed class GameRecordTypeResolverTests
{
    [Fact]
    public void TryGetFactionGetterType_ResolvesSkyrimAndFallout4FactionGetters()
    {
        Mutagen.Bethesda.Plugins.Warmup.Init();

        GameRecordTypeResolver.TryGetFactionGetterType(GameCategory.Skyrim, out var skyrimFaction).ShouldBeTrue();
        skyrimFaction.ShouldBe(typeof(Skyrim.IFactionGetter));

        GameRecordTypeResolver.TryGetFactionGetterType(GameCategory.Fallout4, out var fo4Faction).ShouldBeTrue();
        fo4Faction.ShouldBe(typeof(Fo4.IFactionGetter));
    }

    [Fact]
    public void TryGetGetterTypeForRecordType_ResolvesTopLevelAndNestedSignatures()
    {
        Mutagen.Bethesda.Plugins.Warmup.Init();

        GameRecordTypeResolver.TryGetGetterTypeForRecordType(GameCategory.Skyrim, new RecordType("WEAP"), out var weapType)
            .ShouldBeTrue();
        weapType.ShouldBe(typeof(Skyrim.IWeaponGetter));

        GameRecordTypeResolver.TryGetGetterTypeForRecordType(GameCategory.Skyrim, new RecordType("NPC_"), out var npcType)
            .ShouldBeTrue();
        npcType.ShouldBe(typeof(Skyrim.INpcGetter));

        GameRecordTypeResolver.TryGetGetterTypeForRecordType(GameCategory.Skyrim, new RecordType("NAVM"), out var navmType)
            .ShouldBeTrue();
        navmType.ShouldBe(typeof(Skyrim.INavigationMeshGetter));

        GameRecordTypeResolver.TryGetGetterTypeForRecordType(GameCategory.Fallout4, new RecordType("FACT"), out var fo4FactType)
            .ShouldBeTrue();
        fo4FactType.ShouldBe(typeof(Fo4.IFactionGetter));

        // Polymorphic base types (GMST has GrupRecordType without [AssociatedRecordTypes] on interface)
        GameRecordTypeResolver.TryGetGetterTypeForRecordType(GameCategory.Skyrim, new RecordType("GMST"), out var skyrimGmst)
            .ShouldBeTrue();
        skyrimGmst.ShouldBe(typeof(Skyrim.IGameSettingGetter));

        GameRecordTypeResolver.TryGetGetterTypeForRecordType(GameCategory.Fallout4, new RecordType("GMST"), out var fo4Gmst)
            .ShouldBeTrue();
        fo4Gmst.ShouldBe(typeof(Fo4.IGameSettingGetter));
    }

    [Fact]
    public void GetTopLevelGrupsForType_MapsTopLevelAndNestedTypesAccurately()
    {
        Mutagen.Bethesda.Plugins.Warmup.Init();

        var weapGrups = GameRecordTypeResolver.GetTopLevelGrupsForType(GameCategory.Skyrim, typeof(Skyrim.IWeaponGetter));
        weapGrups.ShouldBe([new RecordType("WEAP")]);

        var gmstGrups = GameRecordTypeResolver.GetTopLevelGrupsForType(GameCategory.Skyrim, typeof(Skyrim.IGameSettingGetter));
        gmstGrups.ShouldBe([new RecordType("GMST")]);

        var navmGrups = GameRecordTypeResolver.GetTopLevelGrupsForType(GameCategory.Skyrim, typeof(Skyrim.INavigationMeshGetter));
        navmGrups.ShouldBe([new RecordType("CELL"), new RecordType("WRLD")], ignoreOrder: true);

        var refrGrups = GameRecordTypeResolver.GetTopLevelGrupsForType(GameCategory.Skyrim, typeof(Skyrim.IPlacedObjectGetter));
        refrGrups.ShouldBe([new RecordType("CELL"), new RecordType("WRLD")], ignoreOrder: true);

        var infoGrups = GameRecordTypeResolver.GetTopLevelGrupsForType(GameCategory.Skyrim, typeof(Skyrim.IDialogResponsesGetter));
        infoGrups.ShouldBe([new RecordType("DIAL")]);
    }
}
