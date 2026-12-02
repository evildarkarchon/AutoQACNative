namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// OS-boundary probe querying volume identity and available free disk space for pre-flight
/// and per-Plugin write guards.
/// </summary>
public interface IDiskSpaceProbe
{
    string? GetVolumeKey(string path);
    long? TryGetAvailableFreeSpaceBytes(string path);
}
