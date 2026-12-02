using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.Core.Runtime;

/// <summary>
/// Default OS disk-space probe backed by <see cref="DriveInfo"/>.
/// </summary>
public sealed class SystemDiskSpaceProbe : IDiskSpaceProbe
{
    public static SystemDiskSpaceProbe Instance { get; } = new();

    public string? GetVolumeKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(fullPath);
            return string.IsNullOrWhiteSpace(root) ? null : root;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public long? TryGetAvailableFreeSpaceBytes(string path)
    {
        var root = GetVolumeKey(path);
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is ArgumentException or DriveNotFoundException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
