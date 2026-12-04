using System.Globalization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Row ViewModel representing a single affected record or record-level warning in the
/// Report → Records DataGrid (<c>FormID</c>, <c>Signature</c>, <c>EditorID</c>, <c>Category</c>,
/// <c>Pass</c>, <c>ActionDetail</c>).
/// </summary>
public sealed class ReportRecordRowViewModel
{
    private ReportRecordRowViewModel(
        PluginKey plugin,
        RecordIdentity? record,
        CleaningFindingCategory? findingCategory,
        CleaningWarningCategory? warningCategory,
        bool isWarning,
        int? passNumber,
        string categoryLabel,
        string actionLabel,
        string detailText)
    {
        Plugin = plugin;
        RawFormId = record?.FormId;
        CopyableFormId = record is not null
            ? record.FormId.ToString("X8", CultureInfo.InvariantCulture)
            : null;
        FormId = CopyableFormId ?? "—";
        Signature = record?.Signature ?? (findingCategory == CleaningFindingCategory.EmptyGroup ? "GRUP" : "—");
        EditorId = record?.EditorId ?? string.Empty;
        EditorIdDisplay = string.IsNullOrWhiteSpace(EditorId) ? "—" : EditorId;
        OriginatingPlugin = record?.OriginatingPlugin.FileName ?? string.Empty;
        FindingCategory = findingCategory;
        WarningCategory = warningCategory;
        IsWarning = isWarning;
        PassNumber = passNumber;
        PassDisplay = passNumber is { } p && p > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Pass {p}")
            : "—";
        Category = categoryLabel;
        Action = actionLabel;
        Detail = detailText;
        ActionDetail = string.IsNullOrWhiteSpace(detailText)
            ? actionLabel
            : string.IsNullOrWhiteSpace(actionLabel)
                ? detailText
                : $"{actionLabel} — {detailText}";
    }

    public PluginKey Plugin { get; }

    public uint? RawFormId { get; }

    public string? CopyableFormId { get; }

    public bool CanCopyFormId => !string.IsNullOrEmpty(CopyableFormId);

    public string FormId { get; }

    public string Signature { get; }

    public string EditorId { get; }

    public string EditorIdDisplay { get; }

    public string OriginatingPlugin { get; }

    public CleaningFindingCategory? FindingCategory { get; }

    public CleaningWarningCategory? WarningCategory { get; }

    public bool IsWarning { get; }

    public int? PassNumber { get; }

    public string PassDisplay { get; }

    public string Category { get; }

    public string Action { get; }

    public string Detail { get; }

    public string ActionDetail { get; }

    public static ReportRecordRowViewModel FromFinding(
        PluginKey plugin,
        CleaningFinding finding,
        CleaningWarning? pairedWarning = null)
    {
        ArgumentNullException.ThrowIfNull(finding);

        var categoryLabel = finding.Category switch
        {
            CleaningFindingCategory.Itm => "ITM",
            CleaningFindingCategory.Udr => "UDR",
            CleaningFindingCategory.DeletedNavmesh => "Deleted NAVM",
            CleaningFindingCategory.EmptyGroup => "Empty Group",
            _ => finding.Category.ToString()
        };

        var actionLabel = finding.Action switch
        {
            CleaningFindingAction.Removed => "Removed",
            CleaningFindingAction.UndeletedAndDisabled => "Undeleted & Disabled",
            CleaningFindingAction.Reported => "Reported",
            CleaningFindingAction.Pruned => "Pruned",
            _ => finding.Action.ToString()
        };

        var detail = !string.IsNullOrWhiteSpace(finding.Detail)
            ? finding.Detail.Trim()
            : pairedWarning?.Message?.Trim() ?? string.Empty;

        var isWarning = pairedWarning is not null || finding.Category == CleaningFindingCategory.DeletedNavmesh;
        var warningCategory = pairedWarning?.Category
            ?? (finding.Category == CleaningFindingCategory.DeletedNavmesh
                ? CleaningWarningCategory.DeletedNavmesh
                : (CleaningWarningCategory?)null);

        return new ReportRecordRowViewModel(
            plugin,
            finding.Record ?? pairedWarning?.Record,
            finding.Category,
            warningCategory,
            isWarning,
            finding.PassNumber > 0 ? finding.PassNumber : pairedWarning?.PassNumber,
            categoryLabel,
            actionLabel,
            detail);
    }

    public static ReportRecordRowViewModel FromWarning(PluginKey plugin, CleaningWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        var categoryLabel = warning.Category == CleaningWarningCategory.DeletedNavmesh
            ? "Deleted NAVM"
            : "Warning";

        var actionLabel = ReportWarningItemViewModel.FormatCategoryLabel(warning.Category);
        var detail = string.IsNullOrWhiteSpace(warning.Detail)
            ? warning.Message.Trim()
            : $"{warning.Message.Trim()} ({warning.Detail.Trim()})";

        return new ReportRecordRowViewModel(
            plugin,
            warning.Record,
            findingCategory: null,
            warningCategory: warning.Category,
            isWarning: true,
            passNumber: warning.PassNumber,
            categoryLabel: categoryLabel,
            actionLabel: actionLabel,
            detailText: detail);
    }

    public bool MatchesFilter(ReportRecordFilterKind filter) => filter switch
    {
        ReportRecordFilterKind.All => true,
        ReportRecordFilterKind.Itm => FindingCategory == CleaningFindingCategory.Itm,
        ReportRecordFilterKind.Udr => FindingCategory == CleaningFindingCategory.Udr,
        ReportRecordFilterKind.DeletedNavmesh => FindingCategory == CleaningFindingCategory.DeletedNavmesh
            || WarningCategory == CleaningWarningCategory.DeletedNavmesh,
        ReportRecordFilterKind.Warnings => IsWarning,
        _ => true
    };

    public bool MatchesSearch(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        var trimmed = query.Trim();
        return FormId.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || Signature.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || EditorId.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || Category.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || ActionDetail.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || OriginatingPlugin.Contains(trimmed, StringComparison.OrdinalIgnoreCase);
    }
}
