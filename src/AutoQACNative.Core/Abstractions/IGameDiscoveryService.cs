using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Settings;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Passive runtime environment classification detected without parsing mod-manager databases or configs.
/// </summary>
public enum RuntimeEnvironmentKind
{
    Mo2Usvfs = 0,
    VortexDeployed = 1,
    ManualOverride = 2,
    NativeDirect = 3
}

/// <summary>
/// Passive runtime environment badge metadata.
/// </summary>
public sealed record RuntimeEnvironmentInfo(
    RuntimeEnvironmentKind Kind,
    string DisplayLabel,
    string? LoadedUsvfsModule = null,
    string? VortexDeploymentMarkerPath = null);

/// <summary>
/// A detected store-edition installation of a Target Game paired with its matching Data/ and default Plugins.txt paths.
/// </summary>
public sealed record DetectedGameInstallation(
    TargetGame Game,
    StoreEdition Edition,
    string StoreAppId,
    string GameDirectory,
    string DataDirectory,
    string DefaultPluginsTxtPath);

/// <summary>
/// Effective Target Game environment resolved from detected store installs, per-game settings overrides,
/// passive mod-manager runtime detection, and install-location safety checks.
/// </summary>
public sealed record ResolvedGameEnvironment(
    TargetGame Game,
    IReadOnlyList<DetectedGameInstallation> DetectedInstallations,
    DetectedGameInstallation? SelectedInstallation,
    string? ActiveDataDirectory,
    string? ActivePluginsTxtPath,
    bool IsManualDataOverride,
    RuntimeEnvironmentInfo RuntimeEnvironment,
    bool IsUnsafeInstallLocation,
    string? UnsafeInstallLocationWarning);

/// <summary>
/// Passively classifies the active runtime environment (MO2 USVFS, Vortex Deployed, Manual Override, Native / Direct)
/// and checks whether the application is unsafely installed inside a Target Game's Data/ folder.
/// </summary>
public interface IRuntimeEnvironmentDetector
{
    RuntimeEnvironmentInfo Detect(string? activeDataDirectory, bool isManualDataOverride);
    bool IsAppInstalledInsideDataDirectory(string appBaseDirectory, string? activeDataDirectory);
}

/// <summary>
/// Discovers store-edition installations per Target Game and resolves active Data/, Plugins.txt, and environment metadata.
/// </summary>
public interface IGameDiscoveryService
{
    IReadOnlyList<DetectedGameInstallation> DiscoverInstallations(TargetGame game);
    ResolvedGameEnvironment ResolveEnvironment(TargetGame game, TargetGameSettings? gameSettings = null);
}
