using AutoQACNative.Core;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Games.Fallout4;
using AutoQACNative.Games.Skyrim;
using Microsoft.Extensions.DependencyInjection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Strings;
using Noggog;
using Shouldly;
using Xunit;

namespace AutoQACNative.Parity.Tests.Fixtures;

public sealed class FixtureDeterminismTests
{
    public static IEnumerable<object[]> AllFixturesData()
        => SyntheticFixtureCatalog.All.Select(static f => new object[] { f.TargetGame, f.FixtureId });

    [Fact]
    public void Catalog_ContainsAllRequiredSharedAndGameSpecificFixturesWithUniqueIds()
    {
        var expectedShared = new[]
        {
            "already-clean",
            "top-level-itm-override-new",
            "multi-master-chain",
            "udr-all-signatures-and-rules",
            "multi-pass-convergence",
            "nested-cell-wrld-navm-navi",
            "semantic-normalizations",
            "header-flags-and-esl-bounds",
            "localized-strings-and-mapmarker",
            "unknown-subrecord-and-corruption",
            "structural-corruption-abort",
            "chained-queue-propagation"
        };

        var expectedSseSpecific = new[]
        {
            "sse-dial-info-pnam",
            "sse-wrld-rnam-and-legacy-subrecords",
            "sse-onam-esm-vs-esp"
        };

        var expectedFo4Specific = new[]
        {
            "fo4-qust-group10-and-orphan",
            "fo4-onam-always-on",
            "fo4-precombine-navm-mhdt"
        };

        var sseIds = SyntheticFixtureCatalog.SkyrimSe.Select(static f => f.FixtureId).ToArray();
        var fo4Ids = SyntheticFixtureCatalog.Fallout4.Select(static f => f.FixtureId).ToArray();

        sseIds.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(sseIds.Length);
        fo4Ids.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(fo4Ids.Length);

        foreach (var shared in expectedShared)
        {
            sseIds.ShouldContain(shared);
            fo4Ids.ShouldContain(shared);
        }

        foreach (var sse in expectedSseSpecific)
        {
            sseIds.ShouldContain(sse);
        }

        foreach (var fo4 in expectedFo4Specific)
        {
            fo4Ids.ShouldContain(fo4);
        }

        SyntheticFixtureCatalog.All.Count.ShouldBe(expectedShared.Length * 2 + expectedSseSpecific.Length + expectedFo4Specific.Length);
    }

    [Theory]
    [MemberData(nameof(AllFixturesData))]
    public void Fixture_RepeatedMaterializations_ProduceIdenticalBytesAndSha256(TargetGame game, string fixtureId)
    {
        var fixture = SyntheticFixtureCatalog.Get(game, fixtureId);
        var inMemoryHash = fixture.ComputeInputSha256();
        inMemoryHash.Length.ShouldBe(64);
        inMemoryHash.ShouldBe(inMemoryHash.ToLowerInvariant());

        using var ws1 = fixture.Materialize();
        using var ws2 = fixture.Materialize();

        ws1.FixtureInputSha256.ShouldBe(inMemoryHash);
        ws2.FixtureInputSha256.ShouldBe(inMemoryHash);
        ws1.MaterializedRelativePaths.ShouldBe(ws2.MaterializedRelativePaths);

        foreach (var relPath in ws1.MaterializedRelativePaths)
        {
            var bytes1 = File.ReadAllBytes(ws1.GetDataFilePath(relPath));
            var bytes2 = File.ReadAllBytes(ws2.GetDataFilePath(relPath));
            bytes1.ShouldBe(bytes2, $"Non-deterministic file bytes detected in '{relPath}' for {game}/{fixtureId}.");
        }

        File.ReadAllText(ws1.PluginsTxtPath).ShouldBe(File.ReadAllText(ws2.PluginsTxtPath));
    }

    [Theory]
    [MemberData(nameof(AllFixturesData))]
    public void Fixture_PluginFiles_ScanCleanlyWithRecordLocatorFrameScannerUnlessAbortExpected(TargetGame game, string fixtureId)
    {
        var fixture = SyntheticFixtureCatalog.Get(game, fixtureId);
        using var provider = CreateScannerProvider();
        var scanner = provider.GetRequiredService<IPluginFrameScanner>();
        var ct = TestContext.Current.CancellationToken;

        using var ws = fixture.Materialize();

        var pluginFiles = ws.MaterializedRelativePaths
            .Where(static p =>
                p.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
                || p.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)
                || p.EndsWith(".esl", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        pluginFiles.ShouldNotBeEmpty();

        foreach (var relPath in pluginFiles)
        {
            var fullPath = ws.GetDataFilePath(relPath);
            var key = PluginKey.Parse(Path.GetFileName(relPath));
            var isCorruptTarget = fixture.ExpectAutoQacAbort
                && string.Equals(Path.GetFileName(relPath), fixture.TargetPluginFileName, StringComparison.OrdinalIgnoreCase);

            if (isCorruptTarget)
            {
                Should.Throw<PluginStructuralCorruptionException>(() => scanner.ScanFile(fullPath, key, game, ct));
            }
            else
            {
                var frameIndex = scanner.ScanFile(fullPath, key, game, ct);
                frameIndex.Plugin.ShouldBe(key);
                frameIndex.Header.Tes4Length.ShouldBeGreaterThanOrEqualTo(24);
            }
        }
    }

    [Fact]
    public void SyntheticArchiveAndStringsBuilder_SkyrimSeBsaV105_ReadableByMutagenArchiveAndStringsLookup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"AutoQACNative_BsaSelfTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var enTable = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                [(10u, "Steel Sword"), (20u, "Whiterun")],
                StringsSource.Normal);
            var deTable = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                [(10u, "Stahlschwert"), (20u, "Weisslauf")],
                StringsSource.Normal);

            var bsaPath = Path.Combine(tempDir, "BsaProbe.bsa");
            var bsaBytes = SyntheticArchiveAndStringsBuilder.BuildSkyrimSeBsa(
            [
                ("Strings/BsaProbe_English.STRINGS", enTable),
                ("Strings/BsaProbe_German.STRINGS", deTable)
            ]);
            File.WriteAllBytes(bsaPath, bsaBytes);

            var reader = Archive.CreateReader(GameRelease.SkyrimSE, new FilePath(bsaPath));
            reader.TryGetFolder("strings", out var stringsFolder).ShouldBeTrue();
            stringsFolder!.Files.Count.ShouldBe(2);

            var lookup = StringsFolderLookupOverlay.TypicalFactory(
                GameRelease.SkyrimSE,
                ModKey.FromNameAndExtension("BsaProbe.esm"),
                new DirectoryPath(tempDir),
                instructions: null);

            lookup.TryLookup(StringsSource.Normal, Language.English, 10u, out var enVal).ShouldBeTrue();
            enVal.ShouldBe("Steel Sword");
            lookup.TryLookup(StringsSource.Normal, Language.German, 10u, out var deVal).ShouldBeTrue();
            deVal.ShouldBe("Stahlschwert");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SyntheticArchiveAndStringsBuilder_Fallout4GnrlBa2_ReadableByMutagenArchiveAndStringsLookup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"AutoQACNative_Ba2SelfTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var enTable = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                [(10u, "Laser Musket"), (20u, "Sanctuary")],
                StringsSource.Normal);
            var deTable = SyntheticArchiveAndStringsBuilder.BuildStringsTable(
                [(10u, "Lasermuskete"), (20u, "Sanctuary")],
                StringsSource.Normal);

            var ba2Path = Path.Combine(tempDir, "Ba2Probe - Main.ba2");
            var ba2Bytes = SyntheticArchiveAndStringsBuilder.BuildFallout4GnrlBa2(
            [
                ("Strings/Ba2Probe_en.STRINGS", enTable),
                ("Strings/Ba2Probe_de.STRINGS", deTable)
            ]);
            File.WriteAllBytes(ba2Path, ba2Bytes);

            var reader = Archive.CreateReader(GameRelease.Fallout4, new FilePath(ba2Path));
            reader.TryGetFolder("strings", out var stringsFolder).ShouldBeTrue();
            stringsFolder!.Files.Count.ShouldBe(2);

            var lookup = StringsFolderLookupOverlay.TypicalFactory(
                GameRelease.Fallout4,
                ModKey.FromNameAndExtension("Ba2Probe.esm"),
                new DirectoryPath(tempDir),
                instructions: null);

            lookup.TryLookup(StringsSource.Normal, Language.English, 10u, out var enVal).ShouldBeTrue();
            enVal.ShouldBe("Laser Musket");
            lookup.TryLookup(StringsSource.Normal, Language.German, 10u, out var deVal).ShouldBeTrue();
            deVal.ShouldBe("Lasermuskete");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static ServiceProvider CreateScannerProvider()
    {
        var services = new ServiceCollection();
        services.AddAutoQACCore();
        services.AddAutoQACSkyrim();
        services.AddAutoQACFallout4();
        return services.BuildServiceProvider();
    }
}
