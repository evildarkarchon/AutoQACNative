using System.Globalization;
using System.Reflection;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Reporting;

/// <summary>
/// Formats a <see cref="CleaningRunReport"/> into a human-readable AutoQACNative plain-text
/// summary (compact clipboard mode) or full <c>.txt</c> export (with per-Plugin affected records).
/// </summary>
public sealed class PlainTextReportFormatter : IPlainTextReportFormatter
{
    public string Format(CleaningRunReport report, PlainTextReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        options ??= new PlainTextReportOptions();

        var sb = new StringBuilder(1024);

        AppendHeader(sb, report, options);
        sb.AppendLine();
        AppendSummary(sb, report);
        sb.AppendLine();
        AppendPluginTable(sb, report);
        sb.AppendLine();
        AppendWarnings(sb, report);

        if (options.IncludeAffectedRecords)
        {
            sb.AppendLine();
            AppendAffectedRecords(sb, report);
        }

        return sb.ToString();
    }

    private static void AppendHeader(StringBuilder sb, CleaningRunReport report, PlainTextReportOptions options)
    {
        var version = ResolveVersion(options.AppVersion);
        var modeLabel = report.Mode == CleaningMode.DryRun ? "Dry Run" : "Live Clean";
        var environment = string.IsNullOrWhiteSpace(options.EnvironmentBadge)
            ? "Unknown"
            : options.EnvironmentBadge.Trim();
        var timestamp = report.CompletedAtUtc
            .ToUniversalTime()
            .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        sb.AppendLine("AutoQACNative Cleaning Report");
        sb.AppendLine("=============================");
        sb.AppendLine(FormattableString.Invariant($"Version:     AutoQACNative v{version}"));
        sb.AppendLine(FormattableString.Invariant($"Target Game: {FormatTargetGame(report.TargetGame)}"));
        sb.AppendLine(FormattableString.Invariant($"Mode:        {modeLabel}"));
        sb.AppendLine(FormattableString.Invariant($"Environment: {environment}"));
        sb.AppendLine(FormattableString.Invariant($"Timestamp:   {timestamp}"));
        sb.AppendLine(FormattableString.Invariant($"Run ID:      {report.RunId:D}"));
        sb.AppendLine(FormattableString.Invariant($"Duration:    {report.Duration.TotalSeconds:0.00}s"));
        sb.AppendLine(FormattableString.Invariant($"Data Dir:    {report.DataDirectory}"));

        if (!string.IsNullOrWhiteSpace(report.BackupDirectory))
        {
            sb.AppendLine(FormattableString.Invariant($"Backup:      {report.BackupDirectory}"));
        }
        else if (report.Mode == CleaningMode.LiveClean)
        {
            sb.AppendLine("Backup:      None");
        }

        sb.AppendLine(FormattableString.Invariant($"Output:      {FormatOutputSummary(report, options)}"));

        if (report.WasCancelled)
        {
            sb.AppendLine("Cancelled:   Yes");
        }

        if (!string.IsNullOrWhiteSpace(report.FatalError))
        {
            sb.AppendLine(FormattableString.Invariant($"Fatal Error: {report.FatalError}"));
        }
    }

    private static void AppendSummary(StringBuilder sb, CleaningRunReport report)
    {
        var totalEmptyGroups = report.Results.Sum(static r => r.EmptyGroupsRemoved);

        sb.AppendLine("Summary");
        sb.AppendLine("-------");

        var statusParts = new List<string>(8)
        {
            FormattableString.Invariant($"Plugins: {report.Results.Count}"),
            FormattableString.Invariant($"Cleaned: {report.CleanedCount}")
        };

        if (report.Mode == CleaningMode.DryRun || report.WouldCleanCount > 0)
        {
            statusParts.Add(FormattableString.Invariant($"Would Clean: {report.WouldCleanCount}"));
        }

        statusParts.Add(FormattableString.Invariant($"Already Clean: {report.AlreadyCleanCount}"));
        statusParts.Add(FormattableString.Invariant($"Skipped: {report.SkippedCount}"));
        statusParts.Add(FormattableString.Invariant($"Failed: {report.FailedCount}"));
        statusParts.Add(FormattableString.Invariant($"Cancelled: {report.CancelledCount}"));
        statusParts.Add(FormattableString.Invariant($"Not Run: {report.NotRunCount}"));

        sb.AppendLine(string.Join(" | ", statusParts));
        sb.AppendLine(FormattableString.Invariant(
            $"ITMs: {report.TotalItms} | UDRs: {report.TotalUdrs} | Deleted NAVM: {report.TotalDeletedNavmeshes} | Empty Groups Removed: {totalEmptyGroups}"));
    }

    private static void AppendPluginTable(StringBuilder sb, CleaningRunReport report)
    {
        sb.AppendLine("Plugins");
        sb.AppendLine("-------");

        if (report.Results.Count == 0)
        {
            sb.AppendLine("None");
            return;
        }

        string[] headers = ["Plugin", "Status", "ITM", "UDR", "NAVM", "Passes", "Pre-CRC", "Post-CRC", "LOOT Note"];
        bool[] rightAlign = [false, false, true, true, true, true, false, false, false];

        var rows = new List<string[]>(report.Results.Count);
        var widths = headers.Select(static h => h.Length).ToArray();

        foreach (var result in report.Results)
        {
            string[] row =
            [
                result.Plugin.FileName,
                FormatStatus(result.Status),
                result.ItmCount.ToString(CultureInfo.InvariantCulture),
                result.UdrCount.ToString(CultureInfo.InvariantCulture),
                result.DeletedNavmeshCount.ToString(CultureInfo.InvariantCulture),
                result.PassesExecuted.ToString(CultureInfo.InvariantCulture),
                FormatCrc(result.PreCleanCrc32),
                FormatCrc(result.PostCleanCrc32),
                FormatLootNote(result)
            ];

            for (var i = 0; i < row.Length; i++)
            {
                if (row[i].Length > widths[i])
                {
                    widths[i] = row[i].Length;
                }
            }

            rows.Add(row);
        }

        AppendTableRow(sb, headers, widths, rightAlign);
        AppendTableSeparator(sb, widths);

        foreach (var row in rows)
        {
            AppendTableRow(sb, row, widths, rightAlign);
        }
    }

    private static void AppendWarnings(StringBuilder sb, CleaningRunReport report)
    {
        var totalWarnings = report.RunWarnings.Count + report.Results.Sum(static r => r.Warnings.Count);
        sb.AppendLine(FormattableString.Invariant($"Warnings ({totalWarnings})"));
        sb.AppendLine("--------");

        if (totalWarnings == 0)
        {
            sb.AppendLine("None");
            return;
        }

        foreach (var warning in report.RunWarnings)
        {
            sb.AppendLine(FormatWarningLine("Run", warning));
        }

        foreach (var result in report.Results)
        {
            foreach (var warning in result.Warnings)
            {
                sb.AppendLine(FormatWarningLine(result.Plugin.FileName, warning));
            }
        }
    }

    private static void AppendAffectedRecords(StringBuilder sb, CleaningRunReport report)
    {
        var totalFindings = report.Results.Sum(static r => r.Findings.Count);
        sb.AppendLine(FormattableString.Invariant($"Affected Records ({totalFindings})"));
        sb.AppendLine("----------------");

        if (totalFindings == 0)
        {
            sb.AppendLine("None");
            return;
        }

        var firstPlugin = true;
        foreach (var result in report.Results)
        {
            if (result.Findings.Count == 0)
            {
                continue;
            }

            if (!firstPlugin)
            {
                sb.AppendLine();
            }

            firstPlugin = false;
            var noun = result.Findings.Count == 1 ? "finding" : "findings";
            sb.AppendLine(FormattableString.Invariant($"{result.Plugin.FileName} ({result.Findings.Count} {noun})"));

            foreach (var finding in result.Findings)
            {
                var recordText = finding.Record is not null
                    ? FormatRecordNotation(finding.Record)
                    : "(Group)";

                var line = FormattableString.Invariant(
                    $"  Pass {finding.PassNumber} | {finding.Category} | {finding.Action} | {recordText}");

                if (!string.IsNullOrWhiteSpace(finding.Detail))
                {
                    line = $"{line} | {finding.Detail}";
                }

                sb.AppendLine(line);
            }
        }
    }

    private static string FormatWarningLine(string scope, CleaningWarning warning)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(scope).Append("] [").Append(warning.Category).Append(']');

        if (warning.PassNumber.HasValue)
        {
            sb.Append(FormattableString.Invariant($" [Pass {warning.PassNumber.Value}]"));
        }

        if (warning.Record is not null)
        {
            sb.Append(' ').Append(FormatRecordNotation(warning.Record));
        }

        sb.Append(' ').Append(warning.Message);

        if (!string.IsNullOrWhiteSpace(warning.Detail))
        {
            sb.Append(" (").Append(warning.Detail).Append(')');
        }

        return sb.ToString();
    }

    private static string FormatRecordNotation(RecordIdentity record)
    {
        var formIdHex = record.FormId.ToString("X8", CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(record.EditorId)
            ? $"[{record.Signature}:{formIdHex}]"
            : $"[{record.Signature}:{formIdHex}] {record.EditorId}";
    }

    private static void AppendTableRow(StringBuilder sb, string[] cells, int[] widths, bool[] rightAlign)
    {
        for (var i = 0; i < cells.Length; i++)
        {
            if (i > 0)
            {
                sb.Append("  ");
            }

            var isLast = i == cells.Length - 1;
            if (isLast && !rightAlign[i])
            {
                sb.Append(cells[i]);
            }
            else if (rightAlign[i])
            {
                sb.Append(cells[i].PadLeft(widths[i]));
            }
            else
            {
                sb.Append(cells[i].PadRight(widths[i]));
            }
        }

        sb.AppendLine();
    }

    private static void AppendTableSeparator(StringBuilder sb, int[] widths)
    {
        for (var i = 0; i < widths.Length; i++)
        {
            if (i > 0)
            {
                sb.Append("  ");
            }

            sb.Append('-', widths[i]);
        }

        sb.AppendLine();
    }

    private static string FormatTargetGame(TargetGame game) => game switch
    {
        TargetGame.SkyrimSE => "Skyrim Special Edition / AE",
        TargetGame.Fallout4 => "Fallout 4",
        _ => game.ToString()
    };

    private static string FormatStatus(CleaningStatus status) => status switch
    {
        CleaningStatus.Cleaned => "Cleaned",
        CleaningStatus.WouldClean => "Would Clean",
        CleaningStatus.AlreadyClean => "Already Clean",
        CleaningStatus.Skipped => "Skipped",
        CleaningStatus.Failed => "Failed",
        CleaningStatus.Cancelled => "Cancelled",
        CleaningStatus.NotRun => "Not Run",
        _ => status.ToString()
    };

    private static string FormatOutputSummary(CleaningRunReport report, PlainTextReportOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.OutputArchivePath))
        {
            return $"Archive ({options.OutputArchivePath})";
        }

        if (!string.IsNullOrWhiteSpace(report.AlternateOutputPath))
        {
            return $"Alternate Output ({report.AlternateOutputPath})";
        }

        return report.Mode == CleaningMode.DryRun
            ? "None (Dry Run)"
            : "In-place (Data Directory)";
    }

    private static string FormatCrc(uint? crc32)
        => crc32.HasValue
            ? $"0x{crc32.Value.ToString("X8", CultureInfo.InvariantCulture)}"
            : "-";

    private static string FormatLootNote(PluginCleaningResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.LootComparison?.InformationalNote))
        {
            return result.LootComparison.InformationalNote.Trim();
        }

        if (result.Status == CleaningStatus.Skipped && !string.IsNullOrWhiteSpace(result.SkipReason))
        {
            return result.SkipReason.Trim();
        }

        if (result.Status == CleaningStatus.Failed && !string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            return result.ErrorMessage.Trim();
        }

        if (result.LootComparison is { PostCleanVerifiedClean: true })
        {
            return "LOOT Verified Clean";
        }

        return result.LootStatus switch
        {
            LootCleaningStatus.KnownDirty => "Known Dirty",
            LootCleaningStatus.KnownClean => "Known Clean",
            LootCleaningStatus.Unknown => FormatUnknownLootReason(result.LootComparison?.PreCleanUnknownReason),
            _ => result.LootStatus.ToString()
        };
    }

    private static string FormatUnknownLootReason(LootUnknownReason? reason) => reason switch
    {
        LootUnknownReason.UnrecognizedCrc => "Unknown (Unrecognized CRC)",
        LootUnknownReason.MetadataUnavailable => "Unknown (Metadata Unavailable)",
        LootUnknownReason.NotInLoot => "Unknown (Not in LOOT)",
        _ => "Unknown"
    };

    private static string ResolveVersion(string? configuredVersion)
    {
        if (!string.IsNullOrWhiteSpace(configuredVersion))
        {
            return configuredVersion.Trim().TrimStart('v', 'V');
        }

        var assembly = typeof(PlainTextReportFormatter).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            return (plusIndex > 0 ? informational[..plusIndex] : informational).TrimStart('v', 'V');
        }

        var version = assembly.GetName().Version;
        return version is not null ? version.ToString(3) : "0.0.0";
    }
}
