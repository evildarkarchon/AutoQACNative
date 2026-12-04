using System.Globalization;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Presentation ViewModel for a single orthogonal non-fatal warning displayed in the Report → Warnings tab.
/// </summary>
public sealed class ReportWarningItemViewModel
{
    public ReportWarningItemViewModel(
        string scope,
        bool isRunLevel,
        CleaningWarning warning)
    {
        ArgumentNullException.ThrowIfNull(warning);

        Scope = string.IsNullOrWhiteSpace(scope) ? "Run" : scope;
        IsRunLevel = isRunLevel;
        Warning = warning;
        Category = warning.Category;
        CategoryLabel = FormatCategoryLabel(warning.Category);
        Message = warning.Message;
        Detail = string.IsNullOrWhiteSpace(warning.Detail) ? null : warning.Detail.Trim();
        HasDetail = !string.IsNullOrWhiteSpace(Detail);
        PassNumber = warning.PassNumber;
        PassDisplay = warning.PassNumber is { } pass && pass > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Pass {pass}")
            : string.Empty;
        HasPass = !string.IsNullOrEmpty(PassDisplay);

        if (warning.Record is { } record)
        {
            CopyableFormId = record.FormId.ToString("X8", CultureInfo.InvariantCulture);
            FormId = CopyableFormId;
            Signature = record.Signature;
            EditorId = record.EditorId;
            RecordNotation = string.IsNullOrWhiteSpace(record.EditorId)
                ? $"[{record.Signature}:{CopyableFormId}]"
                : $"[{record.Signature}:{CopyableFormId}] {record.EditorId}";
        }
    }

    public string Scope { get; }

    public bool IsRunLevel { get; }

    public CleaningWarning Warning { get; }

    public CleaningWarningCategory Category { get; }

    public string CategoryLabel { get; }

    public string Message { get; }

    public string? Detail { get; }

    public bool HasDetail { get; }

    public int? PassNumber { get; }

    public string PassDisplay { get; }

    public bool HasPass { get; }

    public string? FormId { get; }

    public string? CopyableFormId { get; }

    public bool CanCopyFormId => !string.IsNullOrEmpty(CopyableFormId);

    public string? Signature { get; }

    public string? EditorId { get; }

    public string? RecordNotation { get; }

    public bool HasRecord => !string.IsNullOrEmpty(RecordNotation);

    public static string FormatCategoryLabel(CleaningWarningCategory category) => category switch
    {
        CleaningWarningCategory.DeletedNavmesh => "Deleted NAVM",
        CleaningWarningCategory.UnundeletableUdr => "Un-repaired UDR",
        CleaningWarningCategory.LocalizedMapMarkerSkipped => "Localized REFR.FULL Skipped",
        CleaningWarningCategory.UnknownSubrecordPreserved => "Unknown Subrecord Preserved",
        CleaningWarningCategory.RecordParseSkipped => "Record Parse Skipped",
        CleaningWarningCategory.MasterMetadata => "Master Metadata",
        _ => "Warning"
    };
}
