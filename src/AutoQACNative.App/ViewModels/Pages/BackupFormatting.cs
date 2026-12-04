using System.Globalization;

namespace AutoQACNative.App.ViewModels.Pages;

internal static class BackupFormatting
{
    public static string FormatByteSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        const double kilobyte = 1024d;
        const double megabyte = kilobyte * 1024d;
        const double gigabyte = megabyte * 1024d;

        if (bytes < kilobyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        if (bytes < megabyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / kilobyte:0.#} KB");
        }

        if (bytes < gigabyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / megabyte:0.#} MB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / gigabyte:0.##} GB");
    }

    public static string FormatRetentionSummary(bool isBackupEnabled, int? retentionCount)
    {
        if (!isBackupEnabled)
        {
            return "In-place Backups disabled";
        }

        if (retentionCount is null)
        {
            return "Keep Unlimited Backups per Plugin";
        }

        var count = Math.Max(1, retentionCount.Value);
        return count == 1
            ? "Keep last 1 Backup per Plugin"
            : string.Create(CultureInfo.InvariantCulture, $"Keep last {count} Backups per Plugin");
    }
}
