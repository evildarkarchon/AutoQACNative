using System.Diagnostics;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.App.Services;

/// <summary>
/// Platform-neutral OS shell integration isolating Windows Explorer and cross-platform launchers.
/// </summary>
public sealed class PlatformShellService : IPlatformShellService
{
    public void OpenFolder(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        LaunchShellTarget(directoryPath);
    }

    public void RevealFileInExplorer(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{filePath}\"",
                UseShellExecute = false
            });
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "open",
                ArgumentList = { "-R", filePath },
                UseShellExecute = false
            });
            return;
        }

        var parentDirectory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            LaunchShellTarget(parentDirectory);
        }
    }

    public void OpenFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        LaunchShellTarget(filePath);
    }

    public void OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);

        if (!url.IsAbsoluteUri
            || (!url.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                && !url.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Only absolute http/https URIs may be opened.", nameof(url));
        }

        LaunchShellTarget(url.AbsoluteUri);
    }

    private static void LaunchShellTarget(string target)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "open",
                ArgumentList = { target },
                UseShellExecute = false
            });
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "xdg-open",
                ArgumentList = { target },
                UseShellExecute = false
            });
            return;
        }

        throw new PlatformNotSupportedException("Launching OS shell targets is not supported on this platform.");
    }
}
