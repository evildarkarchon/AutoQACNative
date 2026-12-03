using System.Buffers.Binary;
using System.Text;
using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Games.Fallout4;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Shouldly;
using Xunit;

namespace AutoQACNative.Games.Fallout4.Tests;

public sealed class Fallout4TargetGameDescriptorTests
{
    private const uint EsmFlag = 0x0000_0001u;
    private const uint EslFlag = 0x0000_0200u;

    [Fact]
    public void Descriptor_ExposesCanonicalFallout4IdentityAndHardBlockedMaster()
    {
        var descriptor = Fallout4TargetGameDescriptor.Instance;

        descriptor.ShouldBeSameAs(Fallout4TargetGameDescriptor.Instance);
        descriptor.Game.ShouldBe(TargetGame.Fallout4);
        descriptor.DisplayName.ShouldBe("Fallout 4");
        descriptor.GameMasterPlugin.ShouldBe(PluginKey.Parse("Fallout4.esm"));
        descriptor.HardBlockedMasters.ShouldBe([PluginKey.Parse("Fallout4.esm")]);
    }

    [Fact]
    public void Descriptor_ExposesOfficialImplicitMasterPrecedenceAndCreationClubList()
    {
        var descriptor = Fallout4TargetGameDescriptor.Instance;

        descriptor.OfficialImplicitMasters.ShouldBe(
        [
            PluginKey.Parse("Fallout4.esm"),
            PluginKey.Parse("DLCRobot.esm"),
            PluginKey.Parse("DLCworkshop01.esm"),
            PluginKey.Parse("DLCCoast.esm"),
            PluginKey.Parse("DLCworkshop02.esm"),
            PluginKey.Parse("DLCworkshop03.esm"),
            PluginKey.Parse("DLCNukaWorld.esm"),
            PluginKey.Parse("DLCUltraHighResolution.esm")
        ]);
        descriptor.CreationClubFileName.ShouldBe("Fallout4.ccc");
    }

    [Fact]
    public async Task Descriptor_BundlesOverridableSkipListCoveringAllSevenOfficialDlcsWhileHardBlockingFallout4Esm()
    {
        ITargetGameDescriptor descriptor = Fallout4TargetGameDescriptor.Instance;

        PluginKey[] expectedDlcs =
        [
            PluginKey.Parse("DLCRobot.esm"),
            PluginKey.Parse("DLCworkshop01.esm"),
            PluginKey.Parse("DLCCoast.esm"),
            PluginKey.Parse("DLCworkshop02.esm"),
            PluginKey.Parse("DLCworkshop03.esm"),
            PluginKey.Parse("DLCNukaWorld.esm"),
            PluginKey.Parse("DLCUltraHighResolution.esm")
        ];

        descriptor.BundledSkipListPlugins.ShouldBe(expectedDlcs);
        descriptor.BundledSkipListPlugins.ShouldNotContain(PluginKey.Parse("Fallout4.esm"));
        descriptor.BundledSkipListRationale.ShouldNotBeNullOrWhiteSpace();
        descriptor.BundledSkipListRationale.ShouldContain("1.10.163");
        descriptor.BundledSkipListRationale.ShouldContain("1.11.221");

        // Verify two-tier protection integration with ISkipListService:
        // Tier 1 (Hard-Blocked): Fallout4.esm is never overridable.
        // Tier 2 (Bundled Skip List): all 7 official DLCs are default-skipped and overridable;
        // Creation Club and third-party Plugins are cleanable by default.
        var tempConfigDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_skiplist_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempConfigDir);
        try
        {
            var services = new ServiceCollection();
            services.AddSingleton<IAppPaths>(AppPathsResolver.Resolve(
                new AppPathResolutionOptions { CliConfigDir = tempConfigDir }));
            services.AddAutoQACCore();
            services.AddAutoQACFallout4();
            using var provider = services.BuildServiceProvider();

            var skipList = provider.GetRequiredService<ISkipListService>();
            var ct = TestContext.Current.CancellationToken;
            (await skipList.LoadAsync(ct)).IsValid.ShouldBeTrue();

            var hardBlocked = skipList.Evaluate(TargetGame.Fallout4, PluginKey.Parse("Fallout4.esm"));
            hardBlocked.Decision.ShouldBe(SkipListDecision.HardBlockedMaster);
            hardBlocked.IsHardBlocked.ShouldBeTrue();
            hardBlocked.CanOverride.ShouldBeFalse();

            foreach (var dlc in expectedDlcs)
            {
                var dlcEval = skipList.Evaluate(TargetGame.Fallout4, dlc);
                dlcEval.Decision.ShouldBe(SkipListDecision.SkippedByBundledRule, $"Expected bundled skip for {dlc.FileName}.");
                dlcEval.IsSkipped.ShouldBeTrue();
                dlcEval.CanOverride.ShouldBeTrue();
                dlcEval.Reason.ShouldBe(descriptor.BundledSkipListRationale);
            }

            // Explicit user allow override makes a bundled Fallout 4 DLC cleanable.
            var robotDlc = PluginKey.Parse("DLCRobot.esm");
            await skipList.AddAllowOverrideAsync(TargetGame.Fallout4, robotDlc, "User opted in", ct);
            var overriddenEval = skipList.Evaluate(TargetGame.Fallout4, robotDlc);
            overriddenEval.Decision.ShouldBe(SkipListDecision.AllowedByUserOverride);
            overriddenEval.IsSkipped.ShouldBeFalse();
            overriddenEval.OverridesBundledRule.ShouldBeTrue();

            // Creation Club and third-party Plugins are cleanable by default.
            skipList.Evaluate(TargetGame.Fallout4, PluginKey.Parse("ccBGSFO4001-PipBoy(Black).esl"))
                .Decision.ShouldBe(SkipListDecision.Cleanable);
            skipList.Evaluate(TargetGame.Fallout4, PluginKey.Parse("Unofficial Fallout 4 Patch.esp"))
                .Decision.ShouldBe(SkipListDecision.Cleanable);
        }
        finally
        {
            Directory.Delete(tempConfigDir, recursive: true);
        }
    }

    [Fact]
    public void Descriptor_ExposesLootCoordinatesAndBundledMasterlistSnapshotExists()
    {
        var loot = Fallout4TargetGameDescriptor.Instance.LootCoordinates;

        loot.RepositoryName.ShouldBe("fallout4");
        loot.MasterlistBranch.ShouldBe("v0.29");
        loot.BundledRelativePath.ShouldBe("assets/loot/v0.29/fallout4/masterlist.yaml");
        loot.LootAppDataFolderName.ShouldBe("Fallout4");

        var outputMasterlistPath = Path.Combine(AppContext.BaseDirectory, loot.BundledRelativePath);
        File.Exists(outputMasterlistPath).ShouldBeTrue(
            $"Expected bundled Fallout 4 LOOT masterlist at '{outputMasterlistPath}'.");
    }

    [Fact]
    public void Descriptor_ExposesSteamAndGogDiscoverySpecsWithPluginsTxtFolders()
    {
        var specs = Fallout4TargetGameDescriptor.Instance.StoreDiscoverySpecs;

        specs.Count.ShouldBe(2);

        var steam = specs[0];
        steam.Edition.ShouldBe(StoreEdition.Steam);
        steam.StoreAppId.ShouldBe("377160");
        steam.RegistrySubKey.ShouldBe(@"SOFTWARE\WOW6432Node\Bethesda Softworks\Fallout4");
        steam.RegistryValueName.ShouldBe("installed path");
        steam.LocalAppDataFolderName.ShouldBe("Fallout4");

        // Fallout 4 GOG (AppId 1998527297) uses %LocalAppData%\Fallout4 (same folder as Steam).
        var gog = specs[1];
        gog.Edition.ShouldBe(StoreEdition.Gog);
        gog.StoreAppId.ShouldBe("1998527297");
        gog.RegistrySubKey.ShouldBe(@"SOFTWARE\WOW6432Node\GOG.com\Games\1998527297");
        gog.RegistryValueName.ShouldBe("path");
        gog.LocalAppDataFolderName.ShouldBe("Fallout4");
    }

    [Fact]
    public void Descriptor_UsesAlwaysOnamPolicyWithExact17SignaturesAndSupportsOrphanedQuestChildren()
    {
        var descriptor = Fallout4TargetGameDescriptor.Instance;

        descriptor.OnamPolicy.ShouldBe(OnamPolicy.Always);
        descriptor.SupportsOrphanedQuestChildrenGroups.ShouldBeTrue();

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

        // Container and non-ONAM signatures must not be included.
        descriptor.OnamEligibleSignatures.Contains("CELL").ShouldBeFalse();
        descriptor.OnamEligibleSignatures.Contains("WRLD").ShouldBeFalse();
        descriptor.OnamEligibleSignatures.Contains("WEAP").ShouldBeFalse();
        descriptor.OnamEligibleSignatures.Contains("QUST").ShouldBeFalse();
    }

    [Theory]
    [InlineData("MasterPlugin.esm", 0u)]
    [InlineData("LightMaster.esl", 0u)]
    [InlineData("MasterFlagged.esp", EsmFlag)]
    [InlineData("PlainPlugin.esp", 0u)]
    [InlineData("LightOnlyEspfe.esp", EslFlag)]
    public async Task SurgicalPatcher_WithFallout4Descriptor_EnforcesAlwaysOnamPolicyAcrossAllPluginTypes(
        string pluginFileName,
        uint initialTes4Flags)
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACFallout4();
        using var provider = services.BuildServiceProvider();

        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        var patcher = provider.GetRequiredService<ISurgicalPluginPatcher>();
        var ct = TestContext.Current.CancellationToken;

        const uint cellId = 0x0000_0500u;
        const uint keepRefId = 0x0000_0501u;
        const uint itmRefId = 0x0000_0502u;

        var rawPlugin = BuildMinimalFallout4PluginWithStaleOnam(
            initialTes4Flags,
            cellId,
            keepRefId,
            itmRefId);

        var tempDir = Path.Combine(Path.GetTempPath(), $"autoqac_fo4_onam_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var pluginKey = PluginKey.Parse(pluginFileName);
            var outPath = Path.Combine(tempDir, pluginFileName);

            using var source = new MemoryStream(rawPlugin, writable: false);
            var frameIndex = scanner.Scan(source, pluginKey, TargetGame.Fallout4, ct);
            frameIndex.TryGetRecord(PluginKey.Parse("Fallout4.esm"), itmRefId, out var itmRecord).ShouldBeTrue();

            var plan = patcher.BuildPlan(
                source,
                frameIndex,
                new SurgicalPatchRequest
                {
                    DeletedRecordIndices = new HashSet<int> { itmRecord.Index },
                    FinalizeHeaders = true
                },
                ct);

            // Fallout 4 enforces OnamPolicy.Always across .esm, .esl, master-flagged .esp, plain .esp, and .esp (ESL).
            plan.ResultingOnamFormIds.ShouldBe([keepRefId]);

            await using (var dest = File.Create(outPath))
            {
                await patcher.ApplyPlanAsync(source, dest, plan, ct);
            }

            using var overlay = Fallout4Mod.CreateFromBinaryOverlay(
                new ModPath(ModKey.FromFileName(pluginFileName), outPath),
                Fallout4Release.Fallout4);

            overlay.ModHeader.OverriddenForms.ShouldNotBeNull();
            overlay.ModHeader.OverriddenForms.Select(static f => f.FormKey.ID).ShouldBe([keepRefId]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static byte[] BuildMinimalFallout4PluginWithStaleOnam(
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
        BinaryPrimitives.WriteSingleLittleEndian(hedr.AsSpan(0, 4), 1.0f);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr.AsSpan(4, 4), 8u);
        BinaryPrimitives.WriteUInt32LittleEndian(hedr.AsSpan(8, 4), 0x800u);
        WriteSubrecord(tes4Content, "HEDR", hedr);
        WriteSubrecord(tes4Content, "MAST", Encoding.ASCII.GetBytes("Fallout4.esm\0"));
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
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20, 2), 131);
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
