using System.Security.Cryptography;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Fallout4;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using NSubstitute;
using Shouldly;
using Xunit;
using Xunit.Sdk;

namespace AutoQACNative.Parity.Tests.Runner;

public sealed class XEditRunnerSelfTests : IDisposable
{
    private readonly string _tempRoot;

    public XEditRunnerSelfTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"AutoQACNative_RunnerSelfTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        StagingFileOps.TryDeleteDirectory(_tempRoot);
    }

    // -------------------------------------------------------------------------
    // 1. ParityConfig & ParityConfigLoader tests
    // -------------------------------------------------------------------------

    [Fact]
    public void ConfigLoader_RespectsPrecedence_PerGameEnvOverUnifiedEnvOverLocalJson()
    {
        var workDir = CreateSubDir("config-precedence");
        var jsonPath = Path.Combine(workDir, "parity.local.json");
        File.WriteAllText(
            jsonPath,
            """
            {
              "xEditPath": "C:/json/xEdit.exe",
              "sseEditPath": "C:/json/SSEEdit.exe",
              "fo4EditPath": "C:/json/FO4Edit.exe",
              "perPluginTimeoutSeconds": 240,
              "skyrimDataDirectory": "D:/Games/SkyrimSE/Data",
              "fallout4DataDirectory": "D:/Games/Fallout4/Data",
              "strictXEditVersion": true,
              "skipReclean": true,
              "realGamePlugins": {
                "SkyrimSE": ["LocalModA.esp", "LocalModB.esp"],
                "Fallout4": ["Fo4LocalMod.esp"]
              }
            }
            """);

        // Case 1: JSON only (per-game JSON overrides unified JSON)
        var jsonOnly = ParityConfigLoader.Load(
            getEnvironmentVariable: _ => null,
            searchStartDirectory: workDir);

        jsonOnly.ConfigFilePath.ShouldBe(jsonPath);
        jsonOnly.ResolveXEditPath(TargetGame.SkyrimSE).ShouldBe("C:/json/SSEEdit.exe");
        jsonOnly.ResolveXEditPath(TargetGame.Fallout4).ShouldBe("C:/json/FO4Edit.exe");
        jsonOnly.PerPluginTimeout.ShouldBe(TimeSpan.FromSeconds(240));
        jsonOnly.SkyrimDataDirectory.ShouldBe("D:/Games/SkyrimSE/Data");
        jsonOnly.Fallout4DataDirectory.ShouldBe("D:/Games/Fallout4/Data");
        jsonOnly.StrictXEditVersion.ShouldBeTrue();
        jsonOnly.SkipReclean.ShouldBeTrue();
        jsonOnly.GetAdditionalRealGamePlugins(TargetGame.SkyrimSE).ShouldBe(["LocalModA.esp", "LocalModB.esp"]);
        jsonOnly.GetAdditionalRealGamePlugins(TargetGame.Fallout4).ShouldBe(["Fo4LocalMod.esp"]);

        // Case 2: Unified env overrides BOTH per-game JSON and unified JSON
        var unifiedEnv = ParityConfigLoader.Load(
            getEnvironmentVariable: key => key == ParityConfigLoader.EnvXEditPath ? "E:/env/xEdit.exe" : null,
            searchStartDirectory: workDir);

        unifiedEnv.ResolveXEditPath(TargetGame.SkyrimSE).ShouldBe("E:/env/xEdit.exe");
        unifiedEnv.ResolveXEditPath(TargetGame.Fallout4).ShouldBe("E:/env/xEdit.exe");

        // Case 3: Per-game env overrides unified env and JSON
        var perGameEnv = ParityConfigLoader.Load(
            getEnvironmentVariable: key => key switch
            {
                ParityConfigLoader.EnvXEditPath => "E:/env/xEdit.exe",
                ParityConfigLoader.EnvSseEditPath => "F:/env/SSEEdit.exe",
                ParityConfigLoader.EnvSkipReclean => "0",
                ParityConfigLoader.EnvStrictXEditVersion => "false",
                _ => null
            },
            searchStartDirectory: workDir);

        perGameEnv.ResolveXEditPath(TargetGame.SkyrimSE).ShouldBe("F:/env/SSEEdit.exe");
        perGameEnv.ResolveXEditPath(TargetGame.Fallout4).ShouldBe("E:/env/xEdit.exe");
        perGameEnv.SkipReclean.ShouldBeFalse();
        perGameEnv.StrictXEditVersion.ShouldBeFalse();
    }

    [Fact]
    public void ConfigLoader_RespectsAutoQacParityConfigEnvOverride_AndWalksUpDiscovery()
    {
        var parentDir = CreateSubDir("discover-root");
        var nestedDir = Path.Combine(parentDir, "a", "b", "c");
        Directory.CreateDirectory(nestedDir);

        var parentJson = Path.Combine(parentDir, "parity.local.json");
        File.WriteAllText(parentJson, """{ "xEditPath": "C:/parent/xEdit.exe" }""");

        var discovered = ParityConfigLoader.Load(
            getEnvironmentVariable: _ => null,
            searchStartDirectory: nestedDir);

        discovered.ConfigFilePath.ShouldBe(parentJson);
        discovered.ResolveXEditPath(TargetGame.SkyrimSE).ShouldBe("C:/parent/xEdit.exe");

        // Explicit AUTOQAC_PARITY_CONFIG overrides discovered parent file
        var customPath = Path.Combine(CreateSubDir("custom-config"), "my-custom.json");
        File.WriteAllText(customPath, """{ "xEditPath": "C:/custom/xEdit.exe" }""");

        var overridden = ParityConfigLoader.Load(
            getEnvironmentVariable: key => key switch
            {
                ParityConfigLoader.EnvParityConfig => customPath,
                ParityConfigLoader.EnvParityRequired => "1",
                ParityConfigLoader.EnvUpdateGoldens => "1",
                ParityConfigLoader.EnvAllowNonBaselineGoldens => "1",
                _ => null
            },
            searchStartDirectory: nestedDir);

        overridden.ConfigFilePath.ShouldBe(customPath);
        overridden.ResolveXEditPath(TargetGame.Fallout4).ShouldBe("C:/custom/xEdit.exe");
        overridden.ParityRequired.ShouldBeTrue();
        overridden.UpdateGoldens.ShouldBeTrue();
        overridden.AllowNonBaselineGoldens.ShouldBeTrue();

        // Missing explicit AUTOQAC_PARITY_CONFIG fails fast
        var missingPath = Path.Combine(parentDir, "does-not-exist.json");
        Should.Throw<FileNotFoundException>(() => ParityConfigLoader.Load(
            getEnvironmentVariable: key => key == ParityConfigLoader.EnvParityConfig ? missingPath : null,
            searchStartDirectory: nestedDir));
    }

    // -------------------------------------------------------------------------
    // 2. ParityGate skip/fail-closed and version gating tests
    // -------------------------------------------------------------------------

    [Fact]
    public void ParityGate_SkipsWhenParityRequiredUnset_AndFailsClosedWhenRequired()
    {
        var defaultConfig = new ParityConfig { ParityRequired = false };
        var skipException = Should.Throw<SkipException>(
            () => ParityGate.SkipOrFailIfRequired(defaultConfig, "xEdit binary not configured"));
        skipException.Message.ShouldContain("xEdit binary not configured");

        var requiredConfig = new ParityConfig { ParityRequired = true };
        var failException = Should.Throw<InvalidOperationException>(
            () => ParityGate.SkipOrFailIfRequired(requiredConfig, "xEdit binary not configured"));
        failException.Message.ShouldContain(ParityConfigLoader.EnvParityRequired);
        failException.Message.ShouldContain("xEdit binary not configured");
    }

    [Fact]
    public void ParityGate_VersionValidation_MatchesBaseline_WarnsOrFailsPerPolicy()
    {
        var defaultConfig = new ParityConfig();

        // Exact baseline match passes cleanly
        var match = ParityGate.ValidateXEditVersion(defaultConfig, "4.1.5s", isGoldenCapture: false);
        match.IsMatch.ShouldBeTrue();
        match.ShouldFail.ShouldBeFalse();
        match.WarningMessage.ShouldBeNull();
        match.FailureMessage.ShouldBeNull();

        // Mismatch in default mode warns without failing
        var defaultMismatch = ParityGate.ValidateXEditVersion(defaultConfig, "4.1.5f", isGoldenCapture: false);
        defaultMismatch.IsMatch.ShouldBeFalse();
        defaultMismatch.ShouldFail.ShouldBeFalse();
        defaultMismatch.WarningMessage.ShouldNotBeNullOrWhiteSpace();
        defaultMismatch.WarningMessage.ShouldContain("4.1.5f");
        defaultMismatch.WarningMessage.ShouldContain("4.1.5s");

        // Mismatch under AUTOQAC_PARITY_STRICT_XEDIT_VERSION=1 fails
        var strictConfig = new ParityConfig { StrictXEditVersion = true };
        var strictMismatch = ParityGate.ValidateXEditVersion(strictConfig, "4.1.5f", isGoldenCapture: false);
        strictMismatch.IsMatch.ShouldBeFalse();
        strictMismatch.ShouldFail.ShouldBeTrue();
        strictMismatch.FailureMessage.ShouldNotBeNullOrWhiteSpace();
        strictMismatch.FailureMessage.ShouldContain(ParityConfigLoader.EnvStrictXEditVersion);
        Should.Throw<InvalidOperationException>(() => ParityGate.EnforceXEditVersion(strictConfig, "4.1.5f"));

        // Mismatch under AUTOQAC_UPDATE_GOLDENS=1 fails unless explicitly overridden
        var goldenConfig = new ParityConfig { UpdateGoldens = true, AllowNonBaselineGoldens = false };
        var goldenMismatch = ParityGate.ValidateXEditVersion(goldenConfig, "4.1.5f", isGoldenCapture: true);
        goldenMismatch.IsMatch.ShouldBeFalse();
        goldenMismatch.ShouldFail.ShouldBeTrue();
        goldenMismatch.FailureMessage.ShouldNotBeNullOrWhiteSpace();
        goldenMismatch.FailureMessage.ShouldContain(ParityConfigLoader.EnvUpdateGoldens);
        Should.Throw<InvalidOperationException>(() => ParityGate.EnforceXEditVersion(goldenConfig, "4.1.5f", isGoldenCapture: true));

        // Mismatch under AUTOQAC_UPDATE_GOLDENS=1 WITH explicit override warns instead of failing
        var goldenOverrideConfig = new ParityConfig { UpdateGoldens = true, AllowNonBaselineGoldens = true };
        var goldenOverride = ParityGate.ValidateXEditVersion(goldenOverrideConfig, "4.1.5f", isGoldenCapture: true);
        goldenOverride.IsMatch.ShouldBeFalse();
        goldenOverride.ShouldFail.ShouldBeFalse();
        goldenOverride.WarningMessage.ShouldNotBeNullOrWhiteSpace();
        goldenOverride.WarningMessage.ShouldContain(ParityConfigLoader.EnvAllowNonBaselineGoldens);
    }

    // -------------------------------------------------------------------------
    // 3. XEditExecutableStager tests
    // -------------------------------------------------------------------------

    [Fact]
    public void XEditExecutableStager_CopiesExeAndHardcodedDatOnly_StrictlyExcludesIniAndModgroups()
    {
        var sourceDir = CreateSubDir("fake-xedit-source");
        var stagingRoot = CreateSubDir("fake-xedit-staging");

        var exePath = Path.Combine(sourceDir, "xEdit.exe");
        var sseDat = Path.Combine(sourceDir, "Skyrim.Hardcoded.keep.this.with.the.exe.dat");
        var fo4Dat = Path.Combine(sourceDir, "Fallout4.Hardcoded.keep.this.with.the.exe.dat");
        var sseIni = Path.Combine(sourceDir, "SSEEdit.ini");
        var fo4Ini = Path.Combine(sourceDir, "FO4Edit.ini");
        var sneakyIni = Path.Combine(sourceDir, "Skyrim.Hardcoded.settings.ini");
        var modgroups = Path.Combine(sourceDir, "SSEEdit.modgroups");
        var unrelated = Path.Combine(sourceDir, "notes.txt");
        var plainDat = Path.Combine(sourceDir, "other.dat");

        File.WriteAllText(exePath, "MZ-FAKE-XEDIT");
        File.WriteAllText(sseDat, "SSE-HARDCODED");
        File.WriteAllText(fo4Dat, "FO4-HARDCODED");
        File.WriteAllText(sseIni, "[Settings]\nUDRSetScale=1\n");
        File.WriteAllText(fo4Ini, "[Settings]\nUDRSetScale=1\n");
        File.WriteAllText(sneakyIni, "[Settings]\nUDRSetScale=1\n");
        File.WriteAllText(modgroups, "[CustomModGroup]");
        File.WriteAllText(unrelated, "ignore me");
        File.WriteAllText(plainDat, "ignore me too");

        string stagedDir;
        using (var staged = new XEditExecutableStager(stagingRoot).Stage(exePath))
        {
            stagedDir = staged.StagedDirectory;
            File.Exists(staged.StagedExecutablePath).ShouldBeTrue();
            staged.StagedHardcodedDatFiles.Select(Path.GetFileName).ShouldBe(
                ["Fallout4.Hardcoded.keep.this.with.the.exe.dat", "Skyrim.Hardcoded.keep.this.with.the.exe.dat"],
                ignoreOrder: true);

            var allStagedFiles = Directory.GetFiles(staged.StagedDirectory)
                .Select(Path.GetFileName)
                .OrderBy(static n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            allStagedFiles.ShouldBe([
                "Fallout4.Hardcoded.keep.this.with.the.exe.dat",
                "Skyrim.Hardcoded.keep.this.with.the.exe.dat",
                "xEdit.exe"
            ]);
        }

        // Disposed cleanly; source untouched
        Directory.Exists(stagedDir).ShouldBeFalse();
        File.Exists(sseIni).ShouldBeTrue();
        File.Exists(modgroups).ShouldBeTrue();
    }

    // -------------------------------------------------------------------------
    // 4. XEditProcessRunner tests
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(TargetGame.SkyrimSE, "-sse", ".bsa")]
    [InlineData(TargetGame.Fallout4, "-fo4", ".ba2")]
    public async Task XEditProcessRunner_BuildsExactCliArgs_GeneratesArchiveIni_CapturesFreshLog_AndCleansUpOnPass(
        TargetGame game,
        string expectedModeFlag,
        string archiveExt)
    {
        var caseDir = CreateSubDir($"runner-args-{game}");
        var dataDir = Path.Combine(caseDir, "Data");
        Directory.CreateDirectory(dataDir);

        var stagedExe = Path.Combine(caseDir, "xEdit.exe");
        var pluginsTxt = Path.Combine(caseDir, "plugins.txt");
        File.WriteAllText(stagedExe, "FAKE");
        File.WriteAllText(pluginsTxt, "*DirtyMod.esp\n");
        File.WriteAllText(Path.Combine(dataDir, "DirtyMod.esp"), "PLUGIN");

        var interfaceArchive = $"{game} - Interface{archiveExt}";
        var modArchive = $"DirtyMod{(game == TargetGame.Fallout4 ? " - Main" : string.Empty)}{archiveExt}";
        File.WriteAllText(Path.Combine(dataDir, interfaceArchive), "ARCHIVE1");
        File.WriteAllText(Path.Combine(dataDir, modArchive), "ARCHIVE2");

        ProcessLaunchRequest? capturedRequest = null;
        string? observedGameIniText = null;
        string? observedCustomIniText = null;
        var launcher = Substitute.For<IProcessLauncher>();
        launcher.LaunchAsync(Arg.Any<ProcessLaunchRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                capturedRequest = callInfo.Arg<ProcessLaunchRequest>();
                var logArg = capturedRequest.Arguments.Single(a => a.StartsWith("-R:", StringComparison.Ordinal));
                var logPath = logArg["-R:".Length..];
                File.Exists(logPath).ShouldBeFalse("Each invocation must supply a fresh non-preexisting -R: log path.");

                var gameIniPath = capturedRequest.Arguments.Single(a => a.StartsWith("-I:", StringComparison.Ordinal))["-I:".Length..];
                var customIniPath = capturedRequest.Arguments.Single(a => a.StartsWith("-CustomIni:", StringComparison.Ordinal))["-CustomIni:".Length..];
                observedGameIniText = File.ReadAllText(gameIniPath);
                observedCustomIniText = File.ReadAllText(customIniPath);

                File.WriteAllText(logPath, "SSEEdit 4.1.5s x64 (Quick Auto Clean) starting session\nQuick Clean mode finished.\n");
                return Task.FromResult(new ProcessLaunchResult(0, TimedOut: false, TimeSpan.FromMilliseconds(25), "", ""));
            });

        var runner = new XEditProcessRunner(launcher, defaultTimeout: TimeSpan.FromSeconds(30));
        var runTempRoot = CreateSubDir($"runner-temp-{game}");

        var result = await runner.RunAsync(new XEditRunRequest
        {
            TargetGame = game,
            StagedExecutablePath = stagedExe,
            DataDirectory = dataDir,
            PluginsTxtPath = pluginsTxt,
            TargetPluginFileName = "DirtyMod.esp",
            TempRootDirectory = runTempRoot
        }, TestContext.Current.CancellationToken);

        capturedRequest.ShouldNotBeNull();
        result.Succeeded.ShouldBeTrue();
        result.RawLogText.ShouldContain("Quick Clean mode finished.");
        result.TempDirectoryCleanedUp.ShouldBeTrue();
        Directory.Exists(result.RunTempDirectory).ShouldBeFalse();
        result.StagedPluginOutputPath.ShouldBe(Path.Combine(dataDir, "DirtyMod.esp"));

        var args = result.CommandLineArguments;
        args[0].ShouldBe(expectedModeFlag);
        args.ShouldContain($"-D:{dataDir}");
        args.ShouldContain(a => a.StartsWith("-M:", StringComparison.Ordinal));
        args.ShouldContain(a => a.StartsWith("-I:", StringComparison.Ordinal));
        args.ShouldContain(a => a.StartsWith("-CustomIni:", StringComparison.Ordinal));
        args.ShouldContain($"-P:{pluginsTxt}");
        args.ShouldContain(a => a.StartsWith("-B:", StringComparison.Ordinal));
        args.ShouldContain(a => a.StartsWith("-S:", StringComparison.Ordinal));
        args.ShouldContain(a => a.StartsWith("-T:", StringComparison.Ordinal));
        args.ShouldContain(a => a.StartsWith("-R:", StringComparison.Ordinal));
        args.ShouldContain("-DontCache");
        args.ShouldContain("-quickautoclean");
        args.ShouldContain("-autoload");
        args.ShouldContain("-autoexit");
        args[^1].ShouldBe("DirtyMod.esp");

        observedCustomIniText.ShouldBe(string.Empty);
        observedGameIniText.ShouldNotBeNull();
        observedGameIniText.ShouldContain("[Archive]");
        observedGameIniText.ShouldContain($"sResourceArchiveList={interfaceArchive}");
        observedGameIniText.ShouldContain($"sResourceArchiveList2={modArchive}");
    }

    [Theory]
    [InlineData(TargetGame.SkyrimSE, ".sseviewsettings")]
    [InlineData(TargetGame.Fallout4, ".fo4viewsettings")]
    public async Task XEditProcessRunner_SeedsAndCleansUpHeadlessViewSettingsWithoutCleaningOverrides(
        TargetGame game,
        string expectedExtension)
    {
        var caseDir = CreateSubDir($"runner-viewsettings-{game}");
        var dataDir = Path.Combine(caseDir, "Data");
        Directory.CreateDirectory(dataDir);

        var stagedExe = Path.Combine(caseDir, "xEdit.exe");
        var pluginsTxt = Path.Combine(caseDir, "plugins.txt");
        File.WriteAllText(stagedExe, "FAKE");
        File.WriteAllText(pluginsTxt, "*DirtyMod.esp\n");

        var expectedViewSettingsPath = Path.ChangeExtension(pluginsTxt, expectedExtension);
        string? observedViewSettings = null;

        var launcher = Substitute.For<IProcessLauncher>();
        launcher.LaunchAsync(Arg.Any<ProcessLaunchRequest>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                File.Exists(expectedViewSettingsPath).ShouldBeTrue();
                observedViewSettings = File.ReadAllText(expectedViewSettingsPath);
                return Task.FromResult(new ProcessLaunchResult(0, TimedOut: false, TimeSpan.FromMilliseconds(10), "", ""));
            });

        var runner = new XEditProcessRunner(launcher, defaultTimeout: TimeSpan.FromSeconds(15));
        var result = await runner.RunAsync(new XEditRunRequest
        {
            TargetGame = game,
            StagedExecutablePath = stagedExe,
            DataDirectory = dataDir,
            PluginsTxtPath = pluginsTxt,
            TargetPluginFileName = "DirtyMod.esp",
            TempRootDirectory = CreateSubDir($"runner-viewsettings-temp-{game}")
        }, TestContext.Current.CancellationToken);

        result.Succeeded.ShouldBeTrue();
        observedViewSettings.ShouldNotBeNullOrWhiteSpace();
        observedViewSettings.ShouldContain("[DeveloperMessage]");
        observedViewSettings.ShouldContain("Patron=1");
        observedViewSettings.ShouldContain("ShowTip=0");
        observedViewSettings.ShouldNotContain("UDRSetScale");
        observedViewSettings.ShouldNotContain("SimpleRecords");
        File.Exists(expectedViewSettingsPath).ShouldBeFalse("Newly seeded headless viewsettings must be cleaned up on passing runs.");
    }

    [Fact]
    public async Task XEditProcessRunner_UsesDistinctFreshLogFiles_EnforcesSequentialLock_AndHandlesTimeouts()
    {
        var caseDir = CreateSubDir("runner-seq-timeout");
        var dataDir = Path.Combine(caseDir, "Data");
        Directory.CreateDirectory(dataDir);
        var stagedExe = Path.Combine(caseDir, "xEdit.exe");
        var pluginsTxt = Path.Combine(caseDir, "plugins.txt");
        File.WriteAllText(stagedExe, "FAKE");
        File.WriteAllText(pluginsTxt, "*Mod.esp\n");

        var activeConcurrency = 0;
        var maxObservedConcurrency = 0;
        var observedLogPaths = new List<string>();
        var gateLock = new object();

        var sequentialLauncher = Substitute.For<IProcessLauncher>();
        sequentialLauncher.LaunchAsync(Arg.Any<ProcessLaunchRequest>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                var current = Interlocked.Increment(ref activeConcurrency);
                lock (gateLock)
                {
                    if (current > maxObservedConcurrency)
                    {
                        maxObservedConcurrency = current;
                    }

                    var req = callInfo.Arg<ProcessLaunchRequest>();
                    observedLogPaths.Add(req.Arguments.Single(a => a.StartsWith("-R:", StringComparison.Ordinal)));
                }

                await Task.Delay(50, callInfo.Arg<CancellationToken>());
                Interlocked.Decrement(ref activeConcurrency);
                return new ProcessLaunchResult(0, TimedOut: false, TimeSpan.FromMilliseconds(50), "", "");
            });

        var runner = new XEditProcessRunner(sequentialLauncher, defaultTimeout: TimeSpan.FromSeconds(10));
        var tempRoot = CreateSubDir("runner-seq-temp");

        var req1 = new XEditRunRequest
        {
            TargetGame = TargetGame.SkyrimSE,
            StagedExecutablePath = stagedExe,
            DataDirectory = dataDir,
            PluginsTxtPath = pluginsTxt,
            TargetPluginFileName = "Mod.esp",
            TempRootDirectory = tempRoot
        };

        var tasks = new[]
        {
            runner.RunAsync(req1, TestContext.Current.CancellationToken),
            runner.RunAsync(req1, TestContext.Current.CancellationToken)
        };
        var results = await Task.WhenAll(tasks);

        maxObservedConcurrency.ShouldBe(1);
        observedLogPaths.Count.ShouldBe(2);
        observedLogPaths[0].ShouldNotBe(observedLogPaths[1]);
        results.All(r => r.TempDirectoryCleanedUp).ShouldBeTrue();

        // Timeout handling: retains temp directory for diagnosis and marks TimedOut = true
        var timeoutLauncher = Substitute.For<IProcessLauncher>();
        timeoutLauncher.LaunchAsync(Arg.Any<ProcessLaunchRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new ProcessLaunchResult(-1, TimedOut: true, TimeSpan.FromSeconds(5), "", "timeout")));

        var timeoutRunner = new XEditProcessRunner(timeoutLauncher, defaultTimeout: TimeSpan.FromSeconds(5));
        var timeoutResult = await timeoutRunner.RunAsync(req1 with { Timeout = TimeSpan.FromSeconds(2) }, TestContext.Current.CancellationToken);

        timeoutResult.TimedOut.ShouldBeTrue();
        timeoutResult.Succeeded.ShouldBeFalse();
        timeoutResult.TempDirectoryCleanedUp.ShouldBeFalse();
        Directory.Exists(timeoutResult.RunTempDirectory).ShouldBeTrue();
    }

    [Fact]
    public async Task SystemProcessLauncher_EnforcesBoundedTimeoutAndKillsProcessTree()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Launch a quick hanging ping subprocess and verify timeout triggers promptly.
        var result = await SystemProcessLauncher.Instance.LaunchAsync(
            new ProcessLaunchRequest(
                FileName: "cmd.exe",
                Arguments: ["/c", "ping -n 30 127.0.0.1 >nul"],
                WorkingDirectory: _tempRoot,
                Timeout: TimeSpan.FromMilliseconds(250)),
            TestContext.Current.CancellationToken);

        result.TimedOut.ShouldBeTrue();
        result.ExitCode.ShouldBe(-1);
        result.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
    }

    // -------------------------------------------------------------------------
    // 5. RealGameCorpusStager tests
    // -------------------------------------------------------------------------

    [Theory]
    // Skyrim SE inclusions
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Interface.bsa", true)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Misc.bsa", true)]
    [InlineData(TargetGame.SkyrimSE, "Update.bsa", true)]
    [InlineData(TargetGame.SkyrimSE, "Dawnguard.bsa", true)]
    [InlineData(TargetGame.SkyrimSE, "MyTexturesMod.bsa", true)]
    // Skyrim SE exclusions
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Textures0.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Meshes0.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Voices_en0.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Sounds.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Animations.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Shaders.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "Dawnguard - Textures.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "UnrelatedMod.bsa", false)]
    [InlineData(TargetGame.SkyrimSE, "Skyrim - Interface.ba2", false)]
    // Fallout 4 inclusions
    [InlineData(TargetGame.Fallout4, "Fallout4 - Interface.ba2", true)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Misc.ba2", true)]
    [InlineData(TargetGame.Fallout4, "DLCRobot - Main.ba2", true)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Main.ba2", true)]
    // Fallout 4 exclusions
    [InlineData(TargetGame.Fallout4, "Fallout4 - Textures1.ba2", false)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Meshes.ba2", false)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Voices.ba2", false)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Sounds.ba2", false)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Animations.ba2", false)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Shaders.ba2", false)]
    [InlineData(TargetGame.Fallout4, "DLCRobot - Textures.ba2", false)]
    [InlineData(TargetGame.Fallout4, "DLCRobot - Voices_en.ba2", false)]
    [InlineData(TargetGame.Fallout4, "UnrelatedMod - Main.ba2", false)]
    [InlineData(TargetGame.Fallout4, "Fallout4 - Interface.bsa", false)]
    public void RealGameCorpusStager_ArchiveFilter_IncludesOnlyStringBearingArchives(
        TargetGame game,
        string archiveFileName,
        bool expectedIncluded)
    {
        var stems = game == TargetGame.SkyrimSE
            ? new HashSet<string>(["Skyrim", "Update", "Dawnguard", "MyTexturesMod"], StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(["Fallout4", "DLCRobot"], StringComparer.OrdinalIgnoreCase);

        RealGameCorpusStager.ShouldStageArchive(game, archiveFileName, stems).ShouldBe(expectedIncluded);
    }

    [Fact]
    public void RealGameCorpusStager_StagesMinimalTransitiveMasters_StringArchives_SeparateTargets_AndNeverMutatesSource()
    {
        var sourceDataDir = CreateSubDir("source-skyrim-data");
        var sessionTempRoot = CreateSubDir("stager-session-root");

        // Build minimal valid Skyrim SE plugins: Skyrim.esm <- Update.esm <- Dawnguard.esm, plus Unrelated.esp
        WriteMinimalSkyrimPlugin(sourceDataDir, "Skyrim.esm", isMaster: true);
        WriteMinimalSkyrimPlugin(sourceDataDir, "Update.esm", isMaster: true, masters: ["Skyrim.esm"]);
        WriteMinimalSkyrimPlugin(sourceDataDir, "Dawnguard.esm", isMaster: true, masters: ["Skyrim.esm", "Update.esm"]);
        WriteMinimalSkyrimPlugin(sourceDataDir, "HearthFires.esm", isMaster: true, masters: ["Skyrim.esm"]);
        WriteMinimalSkyrimPlugin(sourceDataDir, "Unrelated.esp", isMaster: false, masters: ["Skyrim.esm"]);

        // Add loose Strings\ and mixed archives
        var sourceStringsDir = Path.Combine(sourceDataDir, "Strings");
        Directory.CreateDirectory(sourceStringsDir);
        File.WriteAllText(Path.Combine(sourceStringsDir, "Skyrim_English.STRINGS"), "STRINGS-DATA");

        File.WriteAllText(Path.Combine(sourceDataDir, "Skyrim - Interface.bsa"), "INTERFACE");
        File.WriteAllText(Path.Combine(sourceDataDir, "Skyrim - Misc.bsa"), "MISC");
        File.WriteAllText(Path.Combine(sourceDataDir, "Dawnguard.bsa"), "DAWNGUARD-BSA");
        File.WriteAllText(Path.Combine(sourceDataDir, "Skyrim - Textures0.bsa"), "TEXTURES-SKIP");
        File.WriteAllText(Path.Combine(sourceDataDir, "Skyrim - Meshes0.bsa"), "MESHES-SKIP");
        File.WriteAllText(Path.Combine(sourceDataDir, "Skyrim - Voices_en0.bsa"), "VOICES-SKIP");
        File.WriteAllText(Path.Combine(sourceDataDir, "Skyrim - Sounds.bsa"), "SOUNDS-SKIP");
        File.WriteAllText(Path.Combine(sourceDataDir, "Unrelated.bsa"), "UNRELATED-SKIP");

        var sourceHashesBefore = SnapshotDirectoryHashes(sourceDataDir);

        using var stager = new RealGameCorpusStager(sessionTempRootDirectory: sessionTempRoot);

        // Verify corpus discovery (official + configured additional plugin)
        var config = new ParityConfig
        {
            SkyrimDataDirectory = sourceDataDir,
            RealGamePlugins = new Dictionary<TargetGame, IReadOnlyList<string>>
            {
                [TargetGame.SkyrimSE] = ["Unrelated.esp", "MissingMod.esp"]
            }
        };
        var discovered = RealGameCorpusStager.DiscoverCorpusPlugins(TargetGame.SkyrimSE, sourceDataDir, config);
        discovered.Select(static p => p.FileName).ShouldBe(
            ["Update.esm", "Dawnguard.esm", "HearthFires.esm", "Unrelated.esp"]);

        var resolvedSource = stager.ResolveGameSource(TargetGame.SkyrimSE, config);
        resolvedSource.ShouldNotBeNull();
        resolvedSource.DataDirectory.ShouldBe(Path.GetFullPath(sourceDataDir));
        resolvedSource.IsManualOverride.ShouldBeTrue();

        string caseRootDir;
        using (var stagedCase = stager.StagePluginCase(
            TargetGame.SkyrimSE,
            sourceDataDir,
            PluginKey.Parse("Dawnguard.esm")))
        {
            caseRootDir = stagedCase.CaseRootDirectory;

            stagedCase.TransitiveMasters.Select(static m => m.FileName).ShouldBe(["Skyrim.esm", "Update.esm"]);
            stagedCase.LoadOrderPlugins.Select(static p => p.FileName).ShouldBe(["Skyrim.esm", "Update.esm", "Dawnguard.esm"]);
            stagedCase.HasStringsDirectory.ShouldBeTrue();
            stagedCase.StagedArchives.ShouldBe(["Dawnguard.bsa", "Skyrim - Interface.bsa", "Skyrim - Misc.bsa"]);

            // Both AutoQACNative and xEdit Data dirs have only transitive masters + target + allowed archives + Strings\
            foreach (var stagedDataDir in new[] { stagedCase.AutoQacDataDirectory, stagedCase.XEditDataDirectory })
            {
                File.Exists(Path.Combine(stagedDataDir, "Skyrim.esm")).ShouldBeTrue();
                File.Exists(Path.Combine(stagedDataDir, "Update.esm")).ShouldBeTrue();
                File.Exists(Path.Combine(stagedDataDir, "Dawnguard.esm")).ShouldBeTrue();
                File.Exists(Path.Combine(stagedDataDir, "HearthFires.esm")).ShouldBeFalse();
                File.Exists(Path.Combine(stagedDataDir, "Unrelated.esp")).ShouldBeFalse();

                File.Exists(Path.Combine(stagedDataDir, "Strings", "Skyrim_English.STRINGS")).ShouldBeTrue();
                File.Exists(Path.Combine(stagedDataDir, "Skyrim - Interface.bsa")).ShouldBeTrue();
                File.Exists(Path.Combine(stagedDataDir, "Skyrim - Misc.bsa")).ShouldBeTrue();
                File.Exists(Path.Combine(stagedDataDir, "Dawnguard.bsa")).ShouldBeTrue();

                File.Exists(Path.Combine(stagedDataDir, "Skyrim - Textures0.bsa")).ShouldBeFalse();
                File.Exists(Path.Combine(stagedDataDir, "Skyrim - Meshes0.bsa")).ShouldBeFalse();
                File.Exists(Path.Combine(stagedDataDir, "Skyrim - Voices_en0.bsa")).ShouldBeFalse();
                File.Exists(Path.Combine(stagedDataDir, "Skyrim - Sounds.bsa")).ShouldBeFalse();
                File.Exists(Path.Combine(stagedDataDir, "Unrelated.bsa")).ShouldBeFalse();
            }

            // Minimal plugins.txt contains ONLY transitive masters + target in load order
            var expectedPluginsTxt = "*Skyrim.esm\n*Update.esm\n*Dawnguard.esm\n";
            File.ReadAllText(stagedCase.AutoQacPluginsTxtPath).Replace("\r\n", "\n").ShouldBe(expectedPluginsTxt);
            File.ReadAllText(stagedCase.XEditPluginsTxtPath).Replace("\r\n", "\n").ShouldBe(expectedPluginsTxt);

            // Mutate BOTH staged target copies independently to verify zero cross-contamination and zero source mutation
            File.AppendAllText(stagedCase.AutoQacTargetPluginPath, "AUTOQAC-MUTATION");
            File.AppendAllText(stagedCase.XEditTargetPluginPath, "XEDIT-MUTATION");

            File.ReadAllBytes(stagedCase.AutoQacTargetPluginPath)
                .ShouldNotBe(File.ReadAllBytes(stagedCase.XEditTargetPluginPath));
        }

        // Case workspace cleaned up automatically on Dispose
        Directory.Exists(caseRootDir).ShouldBeFalse();

        // Session cache reused when staging a second case sharing Skyrim.esm & shared archives
        var cachedCountAfterFirst = stager.CachedFileCount;
        using (var secondCase = stager.StagePluginCase(
            TargetGame.SkyrimSE,
            sourceDataDir,
            PluginKey.Parse("HearthFires.esm")))
        {
            secondCase.TransitiveMasters.Select(static m => m.FileName).ShouldBe(["Skyrim.esm"]);
            // Skyrim.esm, Strings file, Interface.bsa, Misc.bsa are all already cached -> no new cache entries needed
            stager.CachedFileCount.ShouldBe(cachedCountAfterFirst);

            // Verify RetainOnDispose keeps workspace when flagged for failure bundle
            secondCase.RetainOnDispose = true;
            secondCase.Dispose();
            Directory.Exists(secondCase.CaseRootDirectory).ShouldBeTrue();
        }

        // Source Data/ is 100% byte-for-byte untouched
        var sourceHashesAfter = SnapshotDirectoryHashes(sourceDataDir);
        sourceHashesAfter.ShouldBe(sourceHashesBefore);
    }

    [Fact]
    public void RealGameCorpusStager_DiscoversFallout4OfficialAndOptionalUltraHighRes_AndFallsBackToGameDiscoveryService()
    {
        var fo4DataDir = CreateSubDir("source-fo4-data");
        File.WriteAllText(Path.Combine(fo4DataDir, "DLCRobot.esm"), "FAKE");
        File.WriteAllText(Path.Combine(fo4DataDir, "DLCworkshop01.esm"), "FAKE");
        File.WriteAllText(Path.Combine(fo4DataDir, "DLCUltraHighResolution.esm"), "FAKE");
        File.WriteAllText(Path.Combine(fo4DataDir, "UserLocalMod.esp"), "FAKE");

        var discovery = Substitute.For<IGameDiscoveryService>();
        discovery.DiscoverInstallations(TargetGame.Fallout4)
            .Returns([
                new DetectedGameInstallation(
                    TargetGame.Fallout4,
                    StoreEdition.Steam,
                    "377160",
                    _tempRoot,
                    fo4DataDir,
                    Path.Combine(_tempRoot, "missing-plugins.txt"))
            ]);

        var config = new ParityConfig
        {
            RealGamePlugins = new Dictionary<TargetGame, IReadOnlyList<string>>
            {
                [TargetGame.Fallout4] = ["UserLocalMod.esp"]
            }
        };

        using var stager = new RealGameCorpusStager(
            discoveryService: discovery,
            sessionTempRootDirectory: CreateSubDir("fo4-discovery-session"));

        var source = stager.ResolveGameSource(TargetGame.Fallout4, config);
        source.ShouldNotBeNull();
        source.IsManualOverride.ShouldBeFalse();
        source.DataDirectory.ShouldBe(Path.GetFullPath(fo4DataDir));

        var corpus = RealGameCorpusStager.DiscoverCorpusPlugins(TargetGame.Fallout4, source.DataDirectory, config);
        corpus.Select(static p => p.FileName).ShouldBe([
            "DLCRobot.esm",
            "DLCworkshop01.esm",
            "DLCUltraHighResolution.esm",
            "UserLocalMod.esp"
        ]);
    }

    // -------------------------------------------------------------------------
    // 6. AutoQacParityRunner tests (Skip List allow-override + Hard-Blocked Master)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task AutoQacParityRunner_SkipListAllowOverride_CleansSyntheticDlcRobotCopy_WhileKeepingFallout4EsmHardBlocked()
    {
        var workDir = CreateSubDir("autoqac-fo4-runner");
        var dataDir = Path.Combine(workDir, "Data");
        var appTempRoot = CreateSubDir("autoqac-app-temp");
        Directory.CreateDirectory(dataDir);

        var fo4Key = ModKey.FromNameAndExtension("Fallout4.esm");
        var dlcRobotKey = ModKey.FromNameAndExtension("DLCRobot.esm");

        // Build synthetic Fallout4.esm containing one MISC record
        var fo4Mod = new Fallout4Mod(fo4Key, Fallout4Release.Fallout4);
        var baseMisc = new Mutagen.Bethesda.Fallout4.MiscItem(new FormKey(fo4Key, 0x000800), Fallout4Release.Fallout4)
        {
            EditorID = "ParityTestMiscItem",
            Value = 42,
            Weight = 1.5f
        };
        fo4Mod.MiscItems.Add(baseMisc);
        fo4Mod.WriteToBinary(Path.Combine(dataDir, fo4Key.FileName));

        // Build synthetic DLCRobot.esm containing an identical ITM override of that MISC record
        var dlcRobotMod = new Fallout4Mod(dlcRobotKey, Fallout4Release.Fallout4);
        dlcRobotMod.ModHeader.MasterReferences.Add(new MasterReference { Master = fo4Key });
        dlcRobotMod.MiscItems.Add(baseMisc.DeepCopy());
        dlcRobotMod.WriteToBinary(
            Path.Combine(dataDir, dlcRobotKey.FileName),
            new BinaryWriteParameters { MastersListContent = MastersListContentOption.NoCheck });

        var pluginsTxt = Path.Combine(workDir, "plugins.txt");
        File.WriteAllText(pluginsTxt, "*Fallout4.esm\n*DLCRobot.esm\n", new UTF8Encoding(false));

        var runner = new AutoQacParityRunner(tempRootDirectory: appTempRoot);

        // 1. Without allowSkipListOverride: DLCRobot.esm is skipped by bundled FO4 DLC Skip List rule
        var defaultReport = await runner.CleanPluginAsync(
            TargetGame.Fallout4,
            dataDir,
            pluginsTxt,
            PluginKey.Parse("DLCRobot.esm"),
            CleaningMode.LiveClean,
            allowSkipListOverride: false,
            ct: TestContext.Current.CancellationToken);

        defaultReport.FatalError.ShouldBeNull();
        defaultReport.Results.Count.ShouldBe(1);
        defaultReport.Results[0].Status.ShouldBe(CleaningStatus.Skipped);

        // 2. With allowSkipListOverride = true in a queue containing BOTH Fallout4.esm and DLCRobot.esm:
        //    - Fallout4.esm MUST remain Hard-Blocked Master (Skipped)
        //    - DLCRobot.esm IS allowed and cleaned (1 ITM removed)
        var overrideReport = await runner.CleanQueueAsync(
            TargetGame.Fallout4,
            dataDir,
            pluginsTxt,
            [PluginKey.Parse("Fallout4.esm"), PluginKey.Parse("DLCRobot.esm")],
            CleaningMode.LiveClean,
            allowSkipListOverride: true,
            ct: TestContext.Current.CancellationToken);

        overrideReport.FatalError.ShouldBeNull();
        overrideReport.Results.Count.ShouldBe(2);

        var fo4Result = overrideReport.Results.Single(r => r.Plugin == PluginKey.Parse("Fallout4.esm"));
        fo4Result.Status.ShouldBe(CleaningStatus.Skipped);
        fo4Result.SkipReason.ShouldNotBeNull();
        fo4Result.SkipReason.ShouldContain(SkipListEvaluation.HardBlockedMasterReason);

        var dlcRobotResult = overrideReport.Results.Single(r => r.Plugin == PluginKey.Parse("DLCRobot.esm"));
        dlcRobotResult.Status.ShouldBe(CleaningStatus.Cleaned);
        dlcRobotResult.ItmCount.ShouldBe(1);

        // 3. Isolated per-run temp app-data directories were cleaned up after each run
        Directory.GetDirectories(appTempRoot).ShouldBeEmpty();
    }

    [Fact]
    public void BuildGameIniContent_EmitsGameSpecificLanguage_EnglishForSkyrimAndEnForFallout4()
    {
        var sseData = CreateSubDir("ini_lang_sse");
        var fo4Data = CreateSubDir("ini_lang_fo4");

        var sseIni = XEditProcessRunner.BuildGameIniContent(TargetGame.SkyrimSE, sseData);
        var fo4Ini = XEditProcessRunner.BuildGameIniContent(TargetGame.Fallout4, fo4Data);

        sseIni.ShouldContain("sLanguage=ENGLISH");
        fo4Ini.ShouldContain("sLanguage=en");
        fo4Ini.ShouldNotContain("sLanguage=ENGLISH");
    }

    [Fact]
    public void RealGameCorpusStager_DisposePreservesCacheReadOnlyAndSeparatesDistinctSourceRoots()
    {
        var dataA = CreateSubDir("distinct_root_a");
        var dataB = CreateSubDir("distinct_root_b");
        WriteMinimalSkyrimPlugin(dataA, "Skyrim.esm", isMaster: true);
        WriteMinimalSkyrimPlugin(dataA, "ModA.esp", isMaster: false, masters: ["Skyrim.esm"]);
        WriteMinimalSkyrimPlugin(dataB, "Skyrim.esm", isMaster: true);
        WriteMinimalSkyrimPlugin(dataB, "ModB.esp", isMaster: false, masters: ["Skyrim.esm"]);

        using var stager = new RealGameCorpusStager(sessionTempRootDirectory: CreateSubDir("stager_ro_sep"));

        using (var caseA = stager.StagePluginCase(TargetGame.SkyrimSE, dataA, PluginKey.Parse("ModA.esp")))
        {
            caseA.TransitiveMasters.ShouldBe([PluginKey.Parse("Skyrim.esm")]);
        }

        // After disposing caseA, the cached master in SessionCacheDirectory must STILL have FileAttributes.ReadOnly.
        var cachedSkyrimFiles = Directory.GetFiles(stager.SessionCacheDirectory, "Skyrim.esm", SearchOption.AllDirectories);
        cachedSkyrimFiles.Length.ShouldBe(1);
        (File.GetAttributes(cachedSkyrimFiles[0]) & FileAttributes.ReadOnly).ShouldNotBe((FileAttributes)0);

        // Staging from a second Data/ root for the same game must create a separate cache entry (no path collision).
        using (var caseB = stager.StagePluginCase(TargetGame.SkyrimSE, dataB, PluginKey.Parse("ModB.esp")))
        {
            caseB.TransitiveMasters.ShouldBe([PluginKey.Parse("Skyrim.esm")]);
        }

        var allCachedSkyrim = Directory.GetFiles(stager.SessionCacheDirectory, "Skyrim.esm", SearchOption.AllDirectories);
        allCachedSkyrim.Length.ShouldBe(2);
        foreach (var cached in allCachedSkyrim)
        {
            (File.GetAttributes(cached) & FileAttributes.ReadOnly).ShouldNotBe((FileAttributes)0);
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private string CreateSubDir(string name)
    {
        var path = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteMinimalSkyrimPlugin(
        string dataDir,
        string fileName,
        bool isMaster,
        string[]? masters = null)
    {
        var modKey = ModKey.FromNameAndExtension(fileName);
        var mod = new SkyrimMod(modKey, SkyrimRelease.SkyrimSE);
        mod.ModHeader.Flags = isMaster ? SkyrimModHeader.HeaderFlag.Master : 0;

        if (masters is not null)
        {
            foreach (var master in masters)
            {
                mod.ModHeader.MasterReferences.Add(new MasterReference
                {
                    Master = ModKey.FromNameAndExtension(master)
                });
            }
        }

        mod.WriteToBinary(
            Path.Combine(dataDir, fileName),
            new BinaryWriteParameters { MastersListContent = MastersListContentOption.NoCheck });
    }

    private static Dictionary<string, string> SnapshotDirectoryHashes(string directory)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(directory, file);
            using var stream = File.OpenRead(file);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            map[relative] = hash;
        }

        return map;
    }
}
