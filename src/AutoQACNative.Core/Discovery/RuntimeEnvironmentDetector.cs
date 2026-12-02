using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;

namespace AutoQACNative.Core.Discovery;

/// <summary>
/// Passively classifies the runtime environment without reading MO2 configs or parsing Vortex JSON files,
/// and detects whether AutoQACNative resides unsafely inside the active Target Game's Data/ folder.
/// </summary>
public sealed class RuntimeEnvironmentDetector : IRuntimeEnvironmentDetector
{
    public const string VortexDeploymentMarkerFileName = "vortex.deployment.json";

    private readonly IUsvfsModuleProbe _usvfsProbe;

    public RuntimeEnvironmentDetector(IUsvfsModuleProbe? usvfsProbe = null)
    {
        _usvfsProbe = usvfsProbe ?? WindowsUsvfsModuleProbe.Instance;
    }

    public RuntimeEnvironmentInfo Detect(string? activeDataDirectory, bool isManualDataOverride)
    {
        var loadedUsvfs = _usvfsProbe.FindLoadedUsvfsModule();
        if (!string.IsNullOrWhiteSpace(loadedUsvfs))
        {
            return new RuntimeEnvironmentInfo(
                RuntimeEnvironmentKind.Mo2Usvfs,
                DisplayLabel: "MO2 USVFS",
                LoadedUsvfsModule: loadedUsvfs);
        }

        if (isManualDataOverride)
        {
            return new RuntimeEnvironmentInfo(
                RuntimeEnvironmentKind.ManualOverride,
                DisplayLabel: "Manual Override");
        }

        var normalizedDataDir = PathNormalization.TryNormalizeDirectoryPath(activeDataDirectory);
        if (normalizedDataDir is not null)
        {
            var markerPath = Path.Combine(normalizedDataDir, VortexDeploymentMarkerFileName);

            // Strict existence-only check: never open or parse vortex.deployment.json.
            if (File.Exists(markerPath))
            {
                return new RuntimeEnvironmentInfo(
                    RuntimeEnvironmentKind.VortexDeployed,
                    DisplayLabel: "Vortex Deployed",
                    VortexDeploymentMarkerPath: markerPath);
            }
        }

        return new RuntimeEnvironmentInfo(
            RuntimeEnvironmentKind.NativeDirect,
            DisplayLabel: "Native / Direct");
    }

    public bool IsAppInstalledInsideDataDirectory(string appBaseDirectory, string? activeDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(appBaseDirectory) || string.IsNullOrWhiteSpace(activeDataDirectory))
        {
            return false;
        }

        return PathNormalization.IsEqualOrSubdirectory(appBaseDirectory, activeDataDirectory);
    }
}
