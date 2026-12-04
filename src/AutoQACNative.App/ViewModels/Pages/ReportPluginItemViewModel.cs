using System.Globalization;
using AutoQACNative.App.Execution;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Presentation ViewModel for a single executed Plugin in the Report master-detail browser,
/// preserving topological execution order and exposing authoritative counts, CRC-32s,
/// LOOT YAML eligibility, subdued advisory LOOT reference, affected records, and warnings.
/// </summary>
public sealed class ReportPluginItemViewModel
{
    public ReportPluginItemViewModel(
        int executionOrderIndex,
        PluginCleaningResult result,
        CleaningMode runMode,
        ILootYamlReportFormatter lootYamlFormatter,
        string? appVersion = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(lootYamlFormatter);

        ExecutionOrderIndex = executionOrderIndex;
        Result = result;
        RunMode = runMode;
        Plugin = result.Plugin;
        FileName = result.Plugin.FileName;
        Status = result.Status;
        StatusLabel = CleaningRunFormatting.FormatStatusLabel(result.Status);

        ItmCount = result.ItmCount;
        UdrCount = result.UdrCount;
        DeletedNavmeshCount = result.DeletedNavmeshCount;
        EmptyGroupsRemoved = result.EmptyGroupsRemoved;
        PassesExecuted = result.PassesExecuted;
        WarningCount = result.Warnings.Count;
        HasWarnings = WarningCount > 0;
        HasChanges = result.Status is CleaningStatus.Cleaned or CleaningStatus.WouldClean
            || result.ItmCount > 0
            || result.UdrCount > 0
            || result.EmptyGroupsRemoved > 0;
        IsFailedOrSkipped = result.Status is CleaningStatus.Failed
            or CleaningStatus.Skipped
            or CleaningStatus.Cancelled
            or CleaningStatus.NotRun;

        PreCleanCrc32 = result.PreCleanCrc32;
        PostCleanCrc32 = result.PostCleanCrc32;
        PreCleanCrcDisplay = FormatCrc(result.PreCleanCrc32);
        PostCleanCrcDisplay = FormatCrc(result.PostCleanCrc32);
        HasPostCleanCrc = result.PostCleanCrc32.HasValue;
        PassesDisplay = result.PassesExecuted switch
        {
            <= 0 => "—",
            1 => "1 pass",
            var count => string.Create(CultureInfo.InvariantCulture, $"{count} passes")
        };
        DurationDisplay = result.Duration > TimeSpan.Zero
            ? string.Create(CultureInfo.InvariantCulture, $"{result.Duration.TotalSeconds:0.00}s")
            : "—";

        SkipReason = string.IsNullOrWhiteSpace(result.SkipReason) ? null : result.SkipReason.Trim();
        ErrorMessage = string.IsNullOrWhiteSpace(result.ErrorMessage) ? null : result.ErrorMessage.Trim();
        SkipOrErrorReason = ErrorMessage ?? SkipReason;
        HasSkipOrErrorReason = !string.IsNullOrWhiteSpace(SkipOrErrorReason);
        OverwroteExistingOutput = result.OverwroteExistingOutput;

        LootReference = new ReportLootReferenceViewModel(result);

        var masterlistResult = lootYamlFormatter.FormatPlugin(
            result,
            runMode,
            new LootYamlReportOptions
            {
                Flavor = LootYamlFlavor.MasterlistPr,
                AppVersion = appVersion
            });

        CanCopyLootYaml = masterlistResult.IsEligible && !string.IsNullOrWhiteSpace(masterlistResult.Yaml);
        MasterlistLootYaml = masterlistResult.Yaml;
        CopyLootYamlIneligibleReason = masterlistResult.IneligibleReason;

        if (CanCopyLootYaml)
        {
            var userlistResult = lootYamlFormatter.FormatPlugin(
                result,
                runMode,
                new LootYamlReportOptions
                {
                    Flavor = LootYamlFlavor.UserlistSafe,
                    AppVersion = appVersion
                });
            UserlistLootYaml = userlistResult.Yaml;
            CopyLootYamlTooltip = "Copy LOOT v0.29 Masterlist PR YAML snippet (open dropdown for Userlist-safe format)";
        }
        else
        {
            UserlistLootYaml = null;
            CopyLootYamlTooltip = CopyLootYamlIneligibleReason
                ?? "This Plugin is not eligible for LOOT YAML metadata.";
        }

        Warnings = result.Warnings
            .Select(w => new ReportWarningItemViewModel(FileName, isRunLevel: false, w))
            .ToArray();

        Records = BuildRecordRows(result);
        RecordCount = Records.Count;
        HasRecords = RecordCount > 0;
        ItmRecordCount = Records.Count(static r => r.MatchesFilter(ReportRecordFilterKind.Itm));
        UdrRecordCount = Records.Count(static r => r.MatchesFilter(ReportRecordFilterKind.Udr));
        DeletedNavmeshRecordCount = Records.Count(static r => r.MatchesFilter(ReportRecordFilterKind.DeletedNavmesh));
        WarningRecordCount = Records.Count(static r => r.MatchesFilter(ReportRecordFilterKind.Warnings));
    }

    public int ExecutionOrderIndex { get; }

    public string ExecutionOrderDisplay => string.Create(CultureInfo.InvariantCulture, $"#{ExecutionOrderIndex + 1}");

    public PluginCleaningResult Result { get; }

    public CleaningMode RunMode { get; }

    public PluginKey Plugin { get; }

    public string FileName { get; }

    public CleaningStatus Status { get; }

    public string StatusLabel { get; }

    public int ItmCount { get; }

    public int UdrCount { get; }

    public int DeletedNavmeshCount { get; }

    public int EmptyGroupsRemoved { get; }

    public int PassesExecuted { get; }

    public int WarningCount { get; }

    public bool HasWarnings { get; }

    public bool HasChanges { get; }

    public bool IsFailedOrSkipped { get; }

    public uint? PreCleanCrc32 { get; }

    public uint? PostCleanCrc32 { get; }

    public string PreCleanCrcDisplay { get; }

    public string PostCleanCrcDisplay { get; }

    public bool HasPostCleanCrc { get; }

    public string PassesDisplay { get; }

    public string DurationDisplay { get; }

    public string? SkipReason { get; }

    public string? ErrorMessage { get; }

    public string? SkipOrErrorReason { get; }

    public bool HasSkipOrErrorReason { get; }

    public bool OverwroteExistingOutput { get; }

    public ReportLootReferenceViewModel LootReference { get; }

    public bool CanCopyLootYaml { get; }

    public string CopyLootYamlTooltip { get; }

    public string? CopyLootYamlIneligibleReason { get; }

    public string? MasterlistLootYaml { get; }

    public string? UserlistLootYaml { get; }

    public IReadOnlyList<ReportRecordRowViewModel> Records { get; }

    public int RecordCount { get; }

    public bool HasRecords { get; }

    public int ItmRecordCount { get; }

    public int UdrRecordCount { get; }

    public int DeletedNavmeshRecordCount { get; }

    public int WarningRecordCount { get; }

    public IReadOnlyList<ReportWarningItemViewModel> Warnings { get; }

    public bool MatchesFilter(ReportPluginFilterKind filter) => filter switch
    {
        ReportPluginFilterKind.All => true,
        ReportPluginFilterKind.Changed => HasChanges,
        ReportPluginFilterKind.Warnings => HasWarnings,
        ReportPluginFilterKind.FailedAndSkipped => IsFailedOrSkipped,
        _ => true
    };

    private static IReadOnlyList<ReportRecordRowViewModel> BuildRecordRows(PluginCleaningResult result)
    {
        if (result.Findings.Count == 0 && result.Warnings.Count == 0)
        {
            return Array.Empty<ReportRecordRowViewModel>();
        }

        var rows = new List<ReportRecordRowViewModel>(result.Findings.Count + result.Warnings.Count);
        var consumedWarningIndices = new HashSet<int>();

        // Index DeletedNavmesh warnings by (FormId, Signature) so a DeletedNavmesh finding and its
        // matching DeletedNavmesh warning merge into a single row rather than duplicating in All.
        var navWarningsByKey = new Dictionary<(uint FormId, string Signature), int>();
        for (var i = 0; i < result.Warnings.Count; i++)
        {
            var warning = result.Warnings[i];
            if (warning.Category == CleaningWarningCategory.DeletedNavmesh && warning.Record is { } rec)
            {
                navWarningsByKey.TryAdd((rec.FormId, rec.Signature), i);
            }
        }

        foreach (var finding in result.Findings)
        {
            CleaningWarning? pairedWarning = null;
            if (finding.Category == CleaningFindingCategory.DeletedNavmesh
                && finding.Record is { } rec
                && navWarningsByKey.TryGetValue((rec.FormId, rec.Signature), out var warningIdx)
                && consumedWarningIndices.Add(warningIdx))
            {
                pairedWarning = result.Warnings[warningIdx];
            }

            rows.Add(ReportRecordRowViewModel.FromFinding(result.Plugin, finding, pairedWarning));
        }

        for (var i = 0; i < result.Warnings.Count; i++)
        {
            if (consumedWarningIndices.Contains(i))
            {
                continue;
            }

            rows.Add(ReportRecordRowViewModel.FromWarning(result.Plugin, result.Warnings[i]));
        }

        return rows;
    }

    private static string FormatCrc(uint? crc32)
        => crc32.HasValue
            ? $"0x{crc32.Value.ToString("X8", CultureInfo.InvariantCulture)}"
            : "—";
}
