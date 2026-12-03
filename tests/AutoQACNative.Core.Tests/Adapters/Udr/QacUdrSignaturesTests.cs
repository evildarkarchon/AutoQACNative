using AutoQACNative.Core.Adapters.Udr;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Adapters.Udr;

public sealed class QacUdrSignaturesTests
{
    [Fact]
    public void AllTwelveSignatures_MatchesExactXEditQacWhitelist()
    {
        string[] expected =
        [
            "REFR", "ACHR", "ACRE", "NAVM",
            "PGRE", "PMIS", "PARW", "PBAR", "PBEA", "PCON", "PFLA", "PHZD"
        ];

        QacUdrSignatures.AllTwelveSignatures.Count.ShouldBe(12);
        foreach (var sig in expected)
        {
            QacUdrSignatures.IsQacUdrCandidateSignature(sig).ShouldBeTrue($"Expected {sig} in 12-signature QAC whitelist.");
            QacUdrSignatures.IsQacUdrCandidateSignature(new RecordType(sig)).ShouldBeTrue();
        }

        QacUdrSignatures.IsNavmeshSignature("NAVM").ShouldBeTrue();
        QacUdrSignatures.IsRepairablePlacedRefSignature("NAVM").ShouldBeFalse();
        QacUdrSignatures.IsRepairablePlacedRefSignature("REFR").ShouldBeTrue();
        QacUdrSignatures.IsRepairablePlacedRefSignature("ACRE").ShouldBeTrue();
    }

    [Theory]
    [InlineData("STAT")]
    [InlineData("NPC_")]
    [InlineData("CELL")]
    [InlineData("WRLD")]
    [InlineData("LAND")]
    [InlineData("INFO")]
    [InlineData("QUST")]
    [InlineData("WEAP")]
    [InlineData("NAVI")]
    public void NonCandidateSignatures_AreNotInQacWhitelist(string signature)
    {
        QacUdrSignatures.IsQacUdrCandidateSignature(signature).ShouldBeFalse();
        QacUdrSignatures.IsRepairablePlacedRefSignature(signature).ShouldBeFalse();
        QacUdrSignatures.IsNavmeshSignature(signature).ShouldBeFalse();
    }

    [Fact]
    public void ResolveRecordType_ReturnsExactFourCharSignatureForMajorRecords()
    {
        var skyrimEsm = ModKey.FromNameAndExtension("Skyrim.esm");

        QacUdrSignatures.ResolveRecordType(new PlacedObject(new FormKey(skyrimEsm, 0x100), SkyrimRelease.SkyrimSE))
            .ShouldBe(new RecordType("REFR"));
        QacUdrSignatures.ResolveRecordType(new PlacedNpc(new FormKey(skyrimEsm, 0x101), SkyrimRelease.SkyrimSE))
            .ShouldBe(new RecordType("ACHR"));
        QacUdrSignatures.ResolveRecordType(new PlacedTrap(new FormKey(skyrimEsm, 0x102), SkyrimRelease.SkyrimSE))
            .ShouldBe(new RecordType("PGRE"));
        QacUdrSignatures.ResolveRecordType(new NavigationMesh(new FormKey(skyrimEsm, 0x103), SkyrimRelease.SkyrimSE))
            .ShouldBe(new RecordType("NAVM"));
        QacUdrSignatures.ResolveRecordType(new Weapon(new FormKey(skyrimEsm, 0x104), SkyrimRelease.SkyrimSE))
            .ShouldBe(new RecordType("WEAP"));
    }
}
