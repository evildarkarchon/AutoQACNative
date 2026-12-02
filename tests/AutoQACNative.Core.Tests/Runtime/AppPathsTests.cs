using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Runtime;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Runtime;

public sealed class AppPathsTests : IDisposable
{
    private readonly string _sandboxRoot;

    public AppPathsTests()
    {
        _sandboxRoot = Path.Combine(Path.GetTempPath(), "AutoQACNative.Tests", $"AppPaths_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_sandboxRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_sandboxRoot))
        {
            Directory.Delete(_sandboxRoot, recursive: true);
        }
    }

    [Fact]
    public void Resolve_CliConfigDirTakesHighestPrecedenceOverEnvVarPortableAndLocalAppData()
    {
        var appDir = CreateSubdirectory("app");
        File.WriteAllText(Path.Combine(appDir, "portable.txt"), string.Empty);
        var cliDir = Path.Combine(_sandboxRoot, "cli-config");
        var envDir = Path.Combine(_sandboxRoot, "env-config");
        var localAppData = Path.Combine(_sandboxRoot, "localappdata");

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            CliConfigDir = cliDir,
            EnvironmentConfigDir = envDir,
            LocalAppDataDirectory = localAppData,
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        paths.ConfigRootSource.ShouldBe(AppConfigRootSource.CliArgument);
        paths.AppConfigRoot.ShouldBe(Path.GetFullPath(cliDir));
        paths.IsPortable.ShouldBeFalse();
        Directory.Exists(paths.AppConfigRoot).ShouldBeTrue();
    }

    [Fact]
    public void Resolve_EnvVarTakesPrecedenceOverPortableMarkerAndLocalAppData()
    {
        var appDir = CreateSubdirectory("app");
        File.WriteAllText(Path.Combine(appDir, "portable"), string.Empty);
        var envDir = Path.Combine(_sandboxRoot, "env-config");
        var localAppData = Path.Combine(_sandboxRoot, "localappdata");

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            EnvironmentConfigDir = envDir,
            LocalAppDataDirectory = localAppData,
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        paths.ConfigRootSource.ShouldBe(AppConfigRootSource.EnvironmentVariable);
        paths.AppConfigRoot.ShouldBe(Path.GetFullPath(envDir));
        paths.IsPortable.ShouldBeFalse();
    }

    [Theory]
    [InlineData("portable")]
    [InlineData("portable.txt")]
    public void Resolve_PortableMarkerNextToAppBaseDirectory_ResolvesUserDataSubdirectory(string markerFileName)
    {
        var appDir = CreateSubdirectory("app");
        File.WriteAllText(Path.Combine(appDir, markerFileName), string.Empty);
        var localAppData = Path.Combine(_sandboxRoot, "localappdata");

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            LocalAppDataDirectory = localAppData,
            TempDirectory = Path.Combine(_sandboxRoot, "temp")
        });

        paths.ConfigRootSource.ShouldBe(AppConfigRootSource.PortableMarker);
        paths.IsPortable.ShouldBeTrue();
        paths.AppConfigRoot.ShouldBe(Path.GetFullPath(Path.Combine(appDir, "userdata")));
        paths.SettingsFilePath.ShouldBe(Path.Combine(paths.AppConfigRoot, "settings.json"));
        paths.SkipListFilePath.ShouldBe(Path.Combine(paths.AppConfigRoot, "skiplist.json"));
        paths.LogsDirectory.ShouldBe(Path.Combine(paths.AppConfigRoot, "logs"));
        paths.ReportsDirectory.ShouldBe(Path.Combine(paths.AppConfigRoot, "reports"));
        paths.BackupsDirectory.ShouldBe(Path.Combine(paths.AppConfigRoot, "backups"));
        paths.LootCacheDirectory.ShouldBe(Path.Combine(paths.AppConfigRoot, "loot"));
        paths.GetTargetGameReportsDirectory(TargetGame.SkyrimSE)
            .ShouldBe(Path.Combine(paths.ReportsDirectory, "SkyrimSE"));
        paths.GetTargetGameBackupsDirectory(TargetGame.Fallout4)
            .ShouldBe(Path.Combine(paths.BackupsDirectory, "Fallout4"));
    }

    [Fact]
    public void Resolve_WithoutOverridesOrPortableMarker_DefaultsToLocalAppDataAutoQACNative()
    {
        var appDir = CreateSubdirectory("app");
        var localAppData = Path.Combine(_sandboxRoot, "localappdata");
        var tempDir = Path.Combine(_sandboxRoot, "temp");

        var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
        {
            AppBaseDirectory = appDir,
            LocalAppDataDirectory = localAppData,
            TempDirectory = tempDir
        });

        paths.ConfigRootSource.ShouldBe(AppConfigRootSource.LocalAppData);
        paths.IsPortable.ShouldBeFalse();
        paths.AppConfigRoot.ShouldBe(Path.GetFullPath(Path.Combine(localAppData, "AutoQACNative")));
        paths.TempRunsRootDirectory.ShouldBe(Path.GetFullPath(Path.Combine(tempDir, "AutoQACNative", "runs")));
    }

    [Fact]
    public void GetBundledAssetPath_RootsStrictlyAtAppBaseDirectoryIndependentOfCurrentDirectory()
    {
        var appDir = CreateSubdirectory("app");
        var unrelatedCwd = CreateSubdirectory("unrelated-cwd");
        var originalCwd = Environment.CurrentDirectory;

        try
        {
            Environment.CurrentDirectory = unrelatedCwd;

            var paths = AppPathsResolver.Resolve(new AppPathResolutionOptions
            {
                AppBaseDirectory = appDir,
                LocalAppDataDirectory = Path.Combine(_sandboxRoot, "localappdata"),
                TempDirectory = Path.Combine(_sandboxRoot, "temp")
            });

            var assetPath = paths.GetBundledAssetPath("assets/loot/v0.29/skyrimse/masterlist.yaml");

            assetPath.ShouldBe(Path.GetFullPath(Path.Combine(appDir, "assets", "loot", "v0.29", "skyrimse", "masterlist.yaml")));
            assetPath.StartsWith(Path.GetFullPath(unrelatedCwd), StringComparison.OrdinalIgnoreCase).ShouldBeFalse();

            Should.Throw<ArgumentException>(() => paths.GetBundledAssetPath("../escape.txt"));
            Should.Throw<ArgumentException>(() => paths.GetBundledAssetPath(Path.Combine(unrelatedCwd, "rooted.txt")));
        }
        finally
        {
            Environment.CurrentDirectory = originalCwd;
        }
    }

    [Theory]
    [InlineData(AppConfigRootSource.CliArgument)]
    [InlineData(AppConfigRootSource.EnvironmentVariable)]
    [InlineData(AppConfigRootSource.PortableMarker)]
    public void Resolve_NonWritableExplicitConfigRoot_ThrowsTypedExceptionWithoutFallbackToLocalAppData(
        AppConfigRootSource expectedSource)
    {
        var appDir = CreateSubdirectory("app");
        var localAppData = Path.Combine(_sandboxRoot, "localappdata");
        var blockedPath = Path.Combine(_sandboxRoot, "blocked-file-not-dir");
        File.WriteAllText(blockedPath, "blocks directory creation");

        string? cliDir = null;
        string? envDir = null;
        string expectedConfiguredPath;

        switch (expectedSource)
        {
            case AppConfigRootSource.CliArgument:
                cliDir = blockedPath;
                expectedConfiguredPath = Path.GetFullPath(blockedPath);
                break;
            case AppConfigRootSource.EnvironmentVariable:
                envDir = blockedPath;
                expectedConfiguredPath = Path.GetFullPath(blockedPath);
                break;
            case AppConfigRootSource.PortableMarker:
                File.WriteAllText(Path.Combine(appDir, "portable"), string.Empty);
                var blockedUserData = Path.Combine(appDir, "userdata");
                File.WriteAllText(blockedUserData, "blocks userdata dir");
                expectedConfiguredPath = Path.GetFullPath(blockedUserData);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(expectedSource));
        }

        var ex = Should.Throw<AppConfigRootNotWritableException>(() =>
            AppPathsResolver.Resolve(new AppPathResolutionOptions
            {
                AppBaseDirectory = appDir,
                CliConfigDir = cliDir,
                EnvironmentConfigDir = envDir,
                LocalAppDataDirectory = localAppData,
                TempDirectory = Path.Combine(_sandboxRoot, "temp")
            }));

        ex.SourceKind.ShouldBe(expectedSource);
        ex.ConfiguredPath.ShouldBe(expectedConfiguredPath);
        Directory.Exists(Path.Combine(localAppData, "AutoQACNative")).ShouldBeFalse();
    }

    [Fact]
    public void Resolve_UnauthorizedAccessOnExplicitConfigRoot_ThrowsTypedExceptionWithoutFallback()
    {
        var appDir = CreateSubdirectory("app");
        var explicitDir = Path.Combine(_sandboxRoot, "protected-dir");
        var localAppData = Path.Combine(_sandboxRoot, "localappdata");
        var failingProbe = new ThrowingWritabilityProbe(new UnauthorizedAccessException("Access to Program Files denied."));

        var ex = Should.Throw<AppConfigRootNotWritableException>(() =>
            AppPathsResolver.Resolve(
                new AppPathResolutionOptions
                {
                    AppBaseDirectory = appDir,
                    CliConfigDir = explicitDir,
                    LocalAppDataDirectory = localAppData,
                    TempDirectory = Path.Combine(_sandboxRoot, "temp")
                },
                failingProbe));

        ex.SourceKind.ShouldBe(AppConfigRootSource.CliArgument);
        ex.ConfiguredPath.ShouldBe(Path.GetFullPath(explicitDir));
        ex.InnerException.ShouldBeOfType<UnauthorizedAccessException>();
        Directory.Exists(Path.Combine(localAppData, "AutoQACNative")).ShouldBeFalse();
    }

    private sealed class ThrowingWritabilityProbe(Exception exception) : IAppConfigRootWritabilityProbe
    {
        public void EnsureWritable(string directoryPath) => throw exception;
    }

    private string CreateSubdirectory(string name)
    {
        var path = Path.Combine(_sandboxRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
