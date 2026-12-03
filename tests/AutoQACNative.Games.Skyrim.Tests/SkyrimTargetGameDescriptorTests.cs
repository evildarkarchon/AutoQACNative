using System.Buffers.Binary;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Skyrim.Tests;

public sealed class SkyrimTargetGameDescriptorTests
{
    private const uint EsmFlag = 0x0000_0001u;
    private const uint EslFlag = 0x0000_0200u;

    [Fact]
    public void Descriptor_ExposesCanonicalSkyrimSeIdentityAndHardBlockedMaster()
    {
        var descriptor = SkyrimTargetGameDescriptor.Instance;

        descriptor.ShouldBeSameAs(SkyrimTargetGameDescriptor.Instance);
        descriptor.Game.ShouldBe(TargetGame.SkyrimSE);
        descriptor.DisplayName.ShouldBe("Skyrim Special Edition / AE");
        descriptor.GameMasterPlugin.ShouldBe(PluginKey.Parse("Skyrim.esm"));
        descriptor.HardBlockedMasters.ShouldBe([PluginKey.Parse("Skyrim.esm")]);
    }

    [Fact]
    public void Descriptor_ExposesOfficialImplicitMasterPrecedenceAndCreationClubList()
    {
        var descriptor = SkyrimTargetGameDescriptor.Instance;

        descriptor.OfficialImplicitMasters.ShouldBe(
        [
            PluginKey.Parse("Skyrim.esm"),
            PluginKey.Parse("Update.esm"),
            PluginKey.Parse("Dawnguard.esm"),
            PluginKey.Parse("HearthFires.esm"),
            PluginKey.Parse("Dragonborn.esm")
        ]);
        descriptor.CreationClubFileName.ShouldBe("Skyrim.ccc");
    }

    [Fact]
    public void Descriptor_HasEmptyBundledSkipListBecauseOfficialDlcsAndUpdateAreCleanable()
    {
        ITargetGameDescriptor descriptor = SkyrimTargetGameDescriptor.Instance;

        descriptor.BundledSkipListPlugins.ShouldBeEmpty();
        descriptor.BundledSkipListRationale.ShouldBeNull();
    }

    [Fact]
    public void Descriptor_ExposesLootCoordinatesAndBundledMasterlistSnapshotExists()
    {
        var loot = SkyrimTargetGameDescriptor.Instance.LootCoordinates;

        loot.RepositoryName.ShouldBe("skyrimse");
        loot.MasterlistBranch.ShouldBe("v0.29");
        loot.BundledRelativePath.ShouldBe("assets/loot/v0.29/skyrimse/masterlist.yaml");
        loot.LootAppDataFolderName.ShouldBe("Skyrim Special Edition");

        var outputMasterlistPath = Path.Combine(AppContext.BaseDirectory, loot.BundledRelativePath);
        File.Exists(outputMasterlistPath).ShouldBeTrue(
            $"Expected bundled Skyrim SE LOOT masterlist at '{outputMasterlistPath}'.");
    }

    [Fact]
    public void Descriptor_ExposesSteamAndGogDiscoverySpecsWithPluginsTxtFolders()
    {
        var specs = SkyrimTargetGameDescriptor.Instance.StoreDiscoverySpecs;

        specs.Count.ShouldBe(2);

        var steam = specs[0];
        steam.Edition.ShouldBe(StoreEdition.Steam);
        steam.StoreAppId.ShouldBe("489830");
        steam.RegistrySubKey.ShouldBe(@"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition");
        steam.RegistryValueName.ShouldBe("installed path");
        steam.LocalAppDataFolderName.ShouldBe("Skyrim Special Edition");

        var gog = specs[1];
        gog.Edition.ShouldBe(StoreEdition.Gog);
        gog.StoreAppId.ShouldBe("1711230643");
        gog.RegistrySubKey.ShouldBe(@"SOFTWARE\WOW6432Node\GOG.com\Games\1711230643");
        gog.RegistryValueName.ShouldBe("path");
        gog.LocalAppDataFolderName.ShouldBe("Skyrim Special Edition GOG");
    }

    [Fact]
    public void Descriptor_UsesEsmAndEslOnlyOnamPolicyWithExact17SignaturesAndNoOrphanedQuestChildren()
    {
        var descriptor = SkyrimTargetGameDescriptor.Instance;

        descriptor.OnamPolicy.ShouldBe(OnamPolicy.EsmAndEslOnly);
        descriptor.SupportsOrphanedQuestChildrenGroups.ShouldBeFalse();

        string[] expectedSignatures =
        [
            "NAVM", "LAND", "REFR", "PGRE", "PMIS", "ACHR", "ACRE",
            "PARW", "PBEA", "PFLA", "PCON", "PBAR", "PHZD",
            "SCEN", "DLBR", "DIAL", "INFO"
        ];

        descriptor.OnamEligibleSignatures.Count.ShouldBe(expectedSignatures.Length);
        foreach (var sig in expectedSignatures)
        {
            descriptor.OnamEligibleSignatures.Contains(sig).ShouldBeTrue($"Expected ONAM signature '{sig}'.");
        }

        // Container and non-ONAM signatures must not be included
        descriptor.OnamEligibleSignatures.Contains("CELL").ShouldBeFalse();
        descriptor.OnamEligibleSignatures.Contains("WRLD").ShouldBeFalse();
        descriptor.OnamEligibleSignatures.Contains("WEAP").ShouldBeFalse();
        descriptor.OnamEligibleSignatures.Contains("QUST").ShouldBeFalse();
    }

    [Theory]
    [InlineData("MasterPlugin.esm", 0u, true)]
    [InlineData("LightMaster.esl", 0u, true)]
    [InlineData("MasterFlagged.esp", EsmFlag, true)]
    [InlineData("PlainPlugin.esp", 0u, false)]
    [InlineData("LightOnlyEspfe.esp", EslFlag, false)]
    public async Task SurgicalPatcher_WithSkyrimDescriptor_EnforcesEsmOnlyOnamPolicy(
        string pluginFileName,
        uint initialTes4Flags,
        bool expectedEmitOnam)
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        using var provider = services.BuildServiceProvider();

        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        var patcher = provider.GetRequiredService<ISurgicalPluginPatcher>();
        var ct = TestContext.Current.CancellationToken;

        const uint cellId = 0x0000_0500u;
        const uint keepRefId = 0x0000_0501u;
        const uint itmRefId = 0x0000_0502u;

        var rawPlugin = BuildMinimalSkyrimPluginWithStaleOnam(
            initialTes4Flags,
            cellId,
            keepRefId,
            itmRefId);

        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_skyrim_onam_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var pluginKey = PluginKey.Parse(pluginFileName);
            var outPath = Path.Combine(tempDir, pluginFileName);

            using var source = new MemoryStream(rawPlugin, writable: false);
            var frameIndex = scanner.Scan(source, pluginKey, TargetGame.SkyrimSE, ct);
            frameIndex.TryGetRecord(PluginKey.Parse("Skyrim.esm"), itmRefId, out var itmRecord).ShouldBeTrue();

            var plan = patcher.BuildPlan(
                source,
                frameIndex,
                new SurgicalPatchRequest
                {
                    DeletedRecordIndices = new HashSet<int> { itmRecord.Index },
                    FinalizeHeaders = true
                },
                ct);

            if (expectedEmitOnam)
            {
                plan.ResultingOnamFormIds.ShouldBe([keepRefId]);
            }
            else
            {
                plan.ResultingOnamFormIds.ShouldBeEmpty();
            }

            await using (var dest = File.Create(outPath))
            {
                await patcher.ApplyPlanAsync(source, dest, plan, ct);
            }

            using var overlay = SkyrimMod.CreateFromBinaryOverlay(
                new ModPath(ModKey.FromFileName(pluginFileName), outPath),
                SkyrimRelease.SkyrimSE);

            if (expectedEmitOnam)
            {
                overlay.ModHeader.OverriddenForms.ShouldNotBeNull();
                overlay.ModHeader.OverriddenForms.Select(static f => f.FormKey.ID).ShouldBe([keepRefId]);
            }
            else
            {
                overlay.ModHeader.OverriddenForms.ShouldBeNull();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static byte[] BuildMinimalSkyrimPluginWithStaleOnam(
        uint tes4Flags,
        uint cellId,
        uint keepRefId,
        uint itmRefId)
    {
        var cell = BuildMajorRecord("CELL", cellId);
        var keepRef = BuildMajorRecord("REFR", keepRefId);
        var itmRef = BuildMajorRecord("REFR", itmRefId);
        var tempGrup = BuildGrup(9, cellId, keepRef, itmRef);
        var cellChildrenGrup = BuildGrup(6, cellId, tempGrup);
        var subBlockGrup = BuildGrup(3, 0u, cell, cellChildrenGrup);
        var blockGrup = BuildGrup(2, 0u, subBlockGrup);
        var cellTopGrup = BuildTopLevelGrup("CELL", blockGrup);

        using var tes4Content = new MemoryStream();
        var hedr = new byte[12];
        BinaryPrimitives.WriteSingleLittleEndian(hedr.AsSpan(0, 4), 1.71f);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr.AsSpan(4, 4), 8u);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr.AsSpan(8, 4), 0x800u);
        WriteSubrecord(tes4Content, "HEDR", hedr);
        WriteSubrecord(tes4Content, "MAST", Encoding.ASCII.GetBytes("Skyrim.esm\0"));
        WriteSubrecord(tes4Content, "DATA", new byte[8]);

        var staleOnam = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(staleOnam.AsSpan(0, 4), keepRefId);
        BinaryPrimitives.WriteUInt32LittleEndian(staleOnam.AsSpan(4, 4), itmRefId);
        WriteSubrecord(tes4Content, "ONAM", staleOnam);

        var tes4 = BuildMajorRecord("TES4", 0u, tes4Flags, tes4Content.ToArray());

        var combined = new byte[tes4.Length + cellTopGrup.Length];
        Buffer.BlockCopy(tes4, 0, combined, 0, tes4.Length);
        Buffer.BlockCopy(cellTopGrup, 0, combined, tes4.Length, cellTopGrup.Length);
        return combined;
    }

    private static byte[] BuildMajorRecord(string sig, uint formId, uint flags = 0u, byte[]? payload = null)
    {
        payload ??= [];
        var buf = new byte[24 + payload.Length];
        Encoding.ASCII.GetBytes(sig).CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), flags);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12, 4), formId);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20, 2), 44);
        if (payload.Length > 0)
        {
            Buffer.BlockCopy(payload, 0, buf, 24, payload.Length);
        }

        return buf;
    }

    private static byte[] BuildTopLevelGrup(string labelSig, params byte[][] children)
    {
        var label = BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(labelSig));
        return BuildGrup(0, label, children);
    }

    private static byte[] BuildGrup(int groupType, uint label, params byte[][] children)
    {
        var totalSize = 24;
        foreach (var child in children)
        {
            totalSize += child.Length;
        }

        var buf = new byte[totalSize];
        Encoding.ASCII.GetBytes("GRUP").CopyTo(buf, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), label);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(12, 4), groupType);

        var offset = 24;
        foreach (var child in children)
        {
            Buffer.BlockCopy(child, 0, buf, offset, child.Length);
            offset += child.Length;
        }

        return buf;
    }

    private static void WriteSubrecord(Stream stream, string sig, ReadOnlySpan<byte> data)
    {
        stream.Write(Encoding.ASCII.GetBytes(sig));
        Span<byte> len = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(len, (ushort)data.Length);
        stream.Write(len);
        stream.Write(data);
    }
}
