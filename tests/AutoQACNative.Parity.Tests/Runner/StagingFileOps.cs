using System.Runtime.InteropServices;

namespace AutoQACNative.Parity.Tests.Runner;

/// <summary>
/// Internal file-staging primitives (hardlink with copy fallback, clean writable copy,
/// and best-effort recursive directory cleanup).
/// </summary>
internal static class StagingFileOps
{
    public static bool HardlinkOrCopyFile(string sourcePath, string destinationPath, bool overwrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        if (overwrite && File.Exists(destinationPath))
        {
            ClearReadOnlyAttribute(destinationPath);
            File.Delete(destinationPath);
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (CreateHardLinkW(destinationPath, sourcePath, IntPtr.Zero))
                {
                    return true;
                }
            }
            catch
            {
                // Fall back to regular file copy.
            }
        }

        File.Copy(sourcePath, destinationPath, overwrite);
        return false;
    }

    public static void CopyFileWritable(string sourcePath, string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        if (File.Exists(destinationPath))
        {
            ClearReadOnlyAttribute(destinationPath);
        }

        File.Copy(sourcePath, destinationPath, overwrite: true);
        ClearReadOnlyAttribute(destinationPath);
    }

    public static void TryDeleteFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            ClearReadOnlyAttribute(filePath);
            File.Delete(filePath);
        }
        catch
        {
            // Best-effort cleanup of temp files.
        }
    }

    public static void TryDeleteDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories))
            {
                ClearReadOnlyAttribute(file);
            }

            Directory.Delete(directoryPath, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of temp workspaces.
        }
    }

    private static void ClearReadOnlyAttribute(string filePath)
    {
        try
        {
            var attrs = File.GetAttributes(filePath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
            }
        }
        catch
        {
            // Best-effort attribute normalization.
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);
}
