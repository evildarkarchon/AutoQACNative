using System.IO.Compression;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Loot;
using AutoQACNative.Core.Runtime;
using AutoQACNative.Core.Storage;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Storage;

public sealed class AlternateOutputServiceTests : IDisposable
{
    private readonly string _sandboxRoot;
    private readonly string _dataDir;
    private readonly string _outputDir;
    private readonly IAppPaths _appPaths;
    private readonly PluginCrc32Hasher _crc32Hasher = new();
    private readonly FixedTimeProvider _timeProvider = new(new DateTimeOffset(2026, 12, 2, 18, 45, 30, TimeSpan.Zero));

    public AlternateOutputServiceTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"AltOut_{Guid.NewGuid():N}");
        var appDir = Path.Combine(_sandboxRoot, "app");
        _dataDir = Path.Combine(_sandboxRoot, "Skyrim", "Data");
        _outputDir = Path.Combine(_sandboxRoot, "CleanedOutput");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(_dataDir);
        Directory.CreateDirectory(_outputDir);

        _appPaths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = Path.Combine(_sandboxRoot, "config"),
            LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            StorageTestHelpers.ClearReadOnlyAttributes(_sandboxRoot);
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    private AlternateOutputService CreateService(
        IDiskSpaceProbe? diskSpaceProbe = null,
        IAtomicFileMover? atomicFileMover = null)
        => new(_appPaths, _crc32Hasher, diskSpaceProbe, atomicFileMover, logger: null, timeProvider: _timeProvider);

    [Fact]
    public void ValidateOutputDirectory_RejectsDataDirectoryAndSubdirectoriesAndAcceptsPathsStrictlyOutsideData()
    {
        var service = CreateService();

        // Reject null/empty/whitespace.
        service.ValidateOutputDirectory(_dataDir, null).IsValid.ShouldBeFalse();
        service.ValidateOutputDirectory(_dataDir, "   ").IsValid.ShouldBeFalse();

        // Reject equal to Data/ (exact, trailing slash, relative traversal, and Windows case variant).
        service.ValidateOutputDirectory(_dataDir, _dataDir).IsValid.ShouldBeFalse();
        service.ValidateOutputDirectory(_dataDir, _dataDir + Path.DirectorySeparatorChar).IsValid.ShouldBeFalse();
        service.ValidateOutputDirectory(_dataDir, Path.Combine(_dataDir, "..", "Data")).IsValid.ShouldBeFalse();
        if (OperatingSystem.IsWindows())
        {
            service.ValidateOutputDirectory(_dataDir, _dataDir.ToUpperInvariant()).IsValid.ShouldBeFalse();
        }

        // Reject subdirectories inside Data/.
        service.ValidateOutputDirectory(_dataDir, Path.Combine(_dataDir, "Cleaned")).IsValid.ShouldBeFalse();
        service.ValidateOutputDirectory(_dataDir, Path.Combine(_dataDir, "Sub", "Nested")).IsValid.ShouldBeFalse();

        // Accept sibling folder sharing prefix ("DataCleaned" next to "Data") and distinct output dir.
        var prefixSibling = Path.Combine(_sandboxRoot, "Skyrim", "DataCleaned");
        var siblingResult = service.ValidateOutputDirectory(_dataDir, prefixSibling);
        siblingResult.IsValid.ShouldBeTrue();
        siblingResult.NormalizedOutputDirectory.ShouldBe(Path.TrimEndingDirectorySeparator(Path.GetFullPath(prefixSibling)));

        var outsideResult = service.ValidateOutputDirectory(_dataDir, _outputDir);
        outsideResult.IsValid.ShouldBeTrue();
        outsideResult.NormalizedOutputDirectory.ShouldBe(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_outputDir)));

        // BeginRunSession also enforces containment rejection.
        Should.Throw<ArgumentException>(() => service.BeginRunSession(new AlternateOutputSessionRequest
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            OutputDirectory = Path.Combine(_dataDir, "Nested"),
            ArchiveAsZip = false
        }));
    }

    [Fact]
    public async Task LooseMode_LeavesDataUntouchedEmitsCleanedOnlyOverlaysCurrentRunMastersAndFlagsOverwrites()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        var masterA = PluginKey.Parse("MasterA.esm");
        var depB = PluginKey.Parse("DepB.esp");
        var cleanC = PluginKey.Parse("CleanC.esp");

        var masterOriginal = Encoding.UTF8.GetBytes("DATA-MASTER-A-ORIGINAL");
        var masterCleaned = Encoding.UTF8.GetBytes("CLEANED-MASTER-A");
        var depOriginal = Encoding.UTF8.GetBytes("DATA-DEP-B-ORIGINAL");
        var depCleaned = Encoding.UTF8.GetBytes("CLEANED-DEP-B");
        var cleanOriginal = Encoding.UTF8.GetBytes("DATA-CLEAN-C-ORIGINAL");

        var masterDataPath = Path.Combine(_dataDir, masterA.FileName);
        var depDataPath = Path.Combine(_dataDir, depB.FileName);
        var cleanDataPath = Path.Combine(_dataDir, cleanC.FileName);
        await File.WriteAllBytesAsync(masterDataPath, masterOriginal, ct);
        await File.WriteAllBytesAsync(depDataPath, depOriginal, ct);
        await File.WriteAllBytesAsync(cleanDataPath, cleanOriginal, ct);

        var originalTimestamp = new DateTime(2022, 3, 1, 9, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(masterDataPath, originalTimestamp);

        // Pre-populate OutputDir with a stale prior-run MasterA.esm and an unrelated file.
        var staleMasterOutPath = Path.Combine(_outputDir, masterA.FileName);
        await File.WriteAllBytesAsync(staleMasterOutPath, Encoding.UTF8.GetBytes("STALE-PRIOR-RUN-MASTER"), ct);
        var unrelatedOutPath = Path.Combine(_outputDir, "README.txt");
        await File.WriteAllTextAsync(unrelatedOutPath, "keep unrelated file", ct);

        using var session = service.BeginRunSession(new AlternateOutputSessionRequest
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            OutputDirectory = _outputDir,
            ArchiveAsZip = false
        });

        // Before MasterA is cleaned in THIS run, ResolvePluginReadPath MUST read from Data/, ignoring stale OutputDir file!
        session.ResolvePluginReadPath(masterA).ShouldBe(masterDataPath);
        session.ResolvePluginReadPath(depB).ShouldBe(depDataPath);

        // Clean MasterA -> overwrites stale file in OutputDir & flags OverwroteExistingOutput = true.
        var masterWrite = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = masterA,
            PatchedPayload = PluginPayloadSource.FromBytes(masterCleaned),
            ItmRemoved = 5,
            UdrRepaired = 1
        }, ct);

        masterWrite.Status.ShouldBe(PluginCommitStatus.Committed);
        masterWrite.OverwroteExistingOutput.ShouldBeTrue();
        masterWrite.OutputFilePath.ShouldBe(staleMasterOutPath);

        // Now ResolvePluginReadPath MUST overlay the current-run cleaned MasterA for downstream dependents!
        session.ResolvePluginReadPath(masterA).ShouldBe(staleMasterOutPath);
        session.ResolvePluginReadPath(depB).ShouldBe(depDataPath);

        // Clean DepB -> new file in OutputDir (OverwroteExistingOutput = false).
        var depWrite = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = depB,
            PatchedPayload = PluginPayloadSource.FromBytes(depCleaned),
            ItmRemoved = 2,
            UdrRepaired = 0
        }, ct);

        depWrite.Status.ShouldBe(PluginCommitStatus.Committed);
        depWrite.OverwroteExistingOutput.ShouldBeFalse();

        // AlreadyClean plugin (0 changes or identical CRC) -> NEVER emitted to OutputDir.
        var cleanWrite = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = cleanC,
            PatchedPayload = PluginPayloadSource.FromBytes(cleanOriginal),
            ItmRemoved = 1,
            UdrRepaired = 0
        }, ct);

        cleanWrite.Status.ShouldBe(PluginCommitStatus.AlreadyClean);
        cleanWrite.OutputFilePath.ShouldBeNull();
        File.Exists(Path.Combine(_outputDir, cleanC.FileName)).ShouldBeFalse();

        var finalized = await session.FinalizeAsync(ct);
        finalized.ArchiveAsZip.ShouldBeFalse();
        finalized.ArchiveFilePath.ShouldBeNull();
        finalized.CleanedPluginCount.ShouldBe(2);
        finalized.EmittedPlugins.ShouldBe([masterA, depB]);

        // Source Data/ is completely untouched (bytes + timestamps), OutputDir has cleaned plugins + unrelated file intact.
        File.ReadAllBytes(masterDataPath).ShouldBe(masterOriginal);
        File.GetLastWriteTimeUtc(masterDataPath).ShouldBe(originalTimestamp);
        File.ReadAllBytes(depDataPath).ShouldBe(depOriginal);
        File.ReadAllBytes(staleMasterOutPath).ShouldBe(masterCleaned);
        File.ReadAllBytes(Path.Combine(_outputDir, depB.FileName)).ShouldBe(depCleaned);
        File.ReadAllText(unrelatedOutPath).ShouldBe("keep unrelated file");
        Directory.GetFiles(_outputDir, "*.autoqac.tmp.*").ShouldBeEmpty();
    }

    [Fact]
    public async Task LooseMode_FailsCleanlyWhenExistingOutputPluginIsReadOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var plugin = PluginKey.Parse("ReadOnlyOut.esp");
        await File.WriteAllBytesAsync(Path.Combine(_dataDir, plugin.FileName), Encoding.UTF8.GetBytes("DATA-ORIG"), ct);

        var existingOutPath = Path.Combine(_outputDir, plugin.FileName);
        var existingBytes = Encoding.UTF8.GetBytes("EXISTING-LOCKED-OUTPUT");
        await File.WriteAllBytesAsync(existingOutPath, existingBytes, ct);
        File.SetAttributes(existingOutPath, File.GetAttributes(existingOutPath) | FileAttributes.ReadOnly);

        using var session = service.BeginRunSession(new AlternateOutputSessionRequest
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            OutputDirectory = _outputDir,
            ArchiveAsZip = false
        });

        var result = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = plugin,
            PatchedPayload = PluginPayloadSource.FromBytes(Encoding.UTF8.GetBytes("NEW-CLEANED")),
            ItmRemoved = 1,
            UdrRepaired = 0
        }, ct);

        result.Status.ShouldBe(PluginCommitStatus.Failed);
        result.ErrorMessage.ShouldNotBeNullOrWhiteSpace();
        result.ErrorMessage.ShouldContain("ReadOnly", Case.Insensitive);
        File.ReadAllBytes(existingOutPath).ShouldBe(existingBytes);
        session.CleanedPluginCount.ShouldBe(0);
    }

    [Fact]
    public async Task ZipMode_StagesCleanedPluginsPackagesFlatArchiveRootZipAndCleansStaging()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        var master = PluginKey.Parse("Dawnguard.esm");
        var dependent = PluginKey.Parse("MyMod.esp");
        var alreadyClean = PluginKey.Parse("CleanMod.esp");

        var masterOrig = Encoding.UTF8.GetBytes("DAWNGUARD-ORIG");
        var masterCleaned = Encoding.UTF8.GetBytes("DAWNGUARD-CLEANED-PAYLOAD");
        var depOrig = Encoding.UTF8.GetBytes("MYMOD-ORIG");
        var depCleaned = Encoding.UTF8.GetBytes("MYMOD-CLEANED-PAYLOAD");
        var cleanOrig = Encoding.UTF8.GetBytes("CLEANMOD-ORIG");

        await File.WriteAllBytesAsync(Path.Combine(_dataDir, master.FileName), masterOrig, ct);
        await File.WriteAllBytesAsync(Path.Combine(_dataDir, dependent.FileName), depOrig, ct);
        await File.WriteAllBytesAsync(Path.Combine(_dataDir, alreadyClean.FileName), cleanOrig, ct);

        string? stagedMasterPath;
        using var session = service.BeginRunSession(new AlternateOutputSessionRequest
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.SkyrimSE,
            DataDirectory = _dataDir,
            OutputDirectory = _outputDir,
            ArchiveAsZip = true
        });

        var masterResult = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = master,
            PatchedPayload = PluginPayloadSource.FromBytes(masterCleaned),
            ItmRemoved = 10,
            UdrRepaired = 2
        }, ct);

        masterResult.Status.ShouldBe(PluginCommitStatus.Committed);
        stagedMasterPath = masterResult.OutputFilePath;
        stagedMasterPath.ShouldNotBeNull();
        // Loose files must NOT be placed directly in OutputDir during .zip mode.
        File.Exists(Path.Combine(_outputDir, master.FileName)).ShouldBeFalse();
        // Downstream dependents resolve the staged Master from the current run.
        session.ResolvePluginReadPath(master).ShouldBe(stagedMasterPath);

        var depResult = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = dependent,
            PatchedPayload = PluginPayloadSource.FromBytes(depCleaned),
            ItmRemoved = 3,
            UdrRepaired = 0
        }, ct);
        depResult.Status.ShouldBe(PluginCommitStatus.Committed);

        var cleanResult = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = alreadyClean,
            PatchedPayload = PluginPayloadSource.FromBytes(cleanOrig),
            ItmRemoved = 0,
            UdrRepaired = 0
        }, ct);
        cleanResult.Status.ShouldBe(PluginCommitStatus.AlreadyClean);

        var finalized = await session.FinalizeAsync(ct);

        finalized.ArchiveAsZip.ShouldBeTrue();
        finalized.CleanedPluginCount.ShouldBe(2);
        finalized.EmittedPlugins.ShouldBe([master, dependent]);
        finalized.ArchiveFilePath.ShouldBe(Path.Combine(_outputDir, "AutoQACNative_SkyrimSE_2026-12-02_18-45-30.zip"));
        File.Exists(finalized.ArchiveFilePath).ShouldBeTrue();

        // OutputDir contains ONLY the .zip (no loose plugins, no stray .tmp files).
        Directory.GetFiles(_outputDir).Select(Path.GetFileName).ShouldBe(["AutoQACNative_SkyrimSE_2026-12-02_18-45-30.zip"]);

        // Temporary staging directory was cleaned up after archive commit.
        File.Exists(stagedMasterPath).ShouldBeFalse();
        Directory.Exists(Path.GetDirectoryName(stagedMasterPath)!).ShouldBeFalse();

        // Inspect archive structure: strictly flat at archive root (no Data/ wrapper or subdirectories).
        using var archive = ZipFile.OpenRead(finalized.ArchiveFilePath!);
        archive.Entries.Select(static e => e.FullName).ShouldBe(["Dawnguard.esm", "MyMod.esp"]);
        foreach (var entry in archive.Entries)
        {
            entry.FullName.ShouldNotContain("/");
            entry.FullName.ShouldNotContain("\\");
        }

        using (var ms = new MemoryStream())
        {
            await using var entryStream = archive.GetEntry("Dawnguard.esm")!.Open();
            await entryStream.CopyToAsync(ms, ct);
            ms.ToArray().ShouldBe(masterCleaned);
        }

        using (var ms = new MemoryStream())
        {
            await using var entryStream = archive.GetEntry("MyMod.esp")!.Open();
            await entryStream.CopyToAsync(ms, ct);
            ms.ToArray().ShouldBe(depCleaned);
        }

        // Source Data/ remained completely untouched.
        File.ReadAllBytes(Path.Combine(_dataDir, master.FileName)).ShouldBe(masterOrig);
        File.ReadAllBytes(Path.Combine(_dataDir, dependent.FileName)).ShouldBe(depOrig);
    }

    [Fact]
    public async Task ZipMode_SkipsEmptyArchiveWhenZeroPluginsCleaned()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        var plugin = PluginKey.Parse("CleanOnly.esp");
        var bytes = Encoding.UTF8.GetBytes("ALREADY-CLEAN");
        await File.WriteAllBytesAsync(Path.Combine(_dataDir, plugin.FileName), bytes, ct);

        using var session = service.BeginRunSession(new AlternateOutputSessionRequest
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.Fallout4,
            DataDirectory = _dataDir,
            OutputDirectory = _outputDir,
            ArchiveAsZip = true
        });

        var write = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = plugin,
            PatchedPayload = PluginPayloadSource.FromBytes(bytes),
            ItmRemoved = 0,
            UdrRepaired = 0
        }, ct);
        write.Status.ShouldBe(PluginCommitStatus.AlreadyClean);

        var finalized = await session.FinalizeAsync(ct);

        finalized.ArchiveAsZip.ShouldBeTrue();
        finalized.ArchiveFilePath.ShouldBeNull();
        finalized.CleanedPluginCount.ShouldBe(0);
        finalized.EmittedPlugins.ShouldBeEmpty();
        Directory.GetFiles(_outputDir, "*.zip").ShouldBeEmpty();
    }

    [Fact]
    public async Task ZipMode_OnPartialOrCancelledRun_StillPackagesAlreadyCleanedPlugins()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();

        var first = PluginKey.Parse("FirstCleaned.esp");
        var second = PluginKey.Parse("CancelledSecond.esp");
        var firstOrig = Encoding.UTF8.GetBytes("FIRST-ORIG");
        var firstCleaned = Encoding.UTF8.GetBytes("FIRST-CLEANED");
        var secondOrig = Encoding.UTF8.GetBytes("SECOND-ORIG");
        var secondCleaned = Encoding.UTF8.GetBytes("SECOND-CLEANED");

        await File.WriteAllBytesAsync(Path.Combine(_dataDir, first.FileName), firstOrig, ct);
        await File.WriteAllBytesAsync(Path.Combine(_dataDir, second.FileName), secondOrig, ct);

        using var session = service.BeginRunSession(new AlternateOutputSessionRequest
        {
            RunId = Guid.NewGuid(),
            TargetGame = TargetGame.Fallout4,
            DataDirectory = _dataDir,
            OutputDirectory = _outputDir,
            ArchiveAsZip = true
        });

        var firstWrite = await session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
        {
            Plugin = first,
            PatchedPayload = PluginPayloadSource.FromBytes(firstCleaned),
            ItmRemoved = 1,
            UdrRepaired = 0
        }, ct);
        firstWrite.Status.ShouldBe(PluginCommitStatus.Committed);

        // Second plugin encounters cancellation before committing.
        using var cancelledCts = new CancellationTokenSource();
        cancelledCts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() =>
            session.WriteCleanedPluginAsync(new AlternateOutputWriteRequest
            {
                Plugin = second,
                PatchedPayload = PluginPayloadSource.FromBytes(secondCleaned),
                ItmRemoved = 1,
                UdrRepaired = 0
            }, cancelledCts.Token));

        // Finalizing the partial run packages the already-cleaned first Plugin cleanly.
        var finalized = await session.FinalizeAsync(ct);

        finalized.ArchiveFilePath.ShouldBe(Path.Combine(_outputDir, "AutoQACNative_Fallout4_2026-12-02_18-45-30.zip"));
        finalized.CleanedPluginCount.ShouldBe(1);
        finalized.EmittedPlugins.ShouldBe([first]);

        using var archive = ZipFile.OpenRead(finalized.ArchiveFilePath!);
        archive.Entries.Select(static e => e.FullName).ShouldBe(["FirstCleaned.esp"]);
    }
}
