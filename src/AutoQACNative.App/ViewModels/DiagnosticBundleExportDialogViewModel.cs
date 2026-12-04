using System.Collections.ObjectModel;
using System.Globalization;
using AutoQACNative.Core.Abstractions;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Presentation item for a single file included in a Diagnostic Bundle confirmation preview.
/// </summary>
public sealed class DiagnosticBundleEntryItemViewModel
{
    public DiagnosticBundleEntryItemViewModel(DiagnosticBundleEntryPreview entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArchivePath = entry.ArchivePath;
        Kind = entry.Kind;
        KindLabel = FormatKindLabel(entry.Kind);
        Description = entry.Description;
        EstimatedBytes = entry.EstimatedBytes;
        EstimatedSizeText = entry.EstimatedBytes is { } bytes ? FormatByteSize(bytes) : "Generated";
        IsRedacted = entry.IsRedacted;
        RedactionBadgeText = entry.IsRedacted ? "Redacted" : "Unredacted";
    }

    public string ArchivePath { get; }

    public DiagnosticBundleEntryKind Kind { get; }

    public string KindLabel { get; }

    public string Description { get; }

    public long? EstimatedBytes { get; }

    public string EstimatedSizeText { get; }

    public bool IsRedacted { get; }

    public string RedactionBadgeText { get; }

    private static string FormatKindLabel(DiagnosticBundleEntryKind kind) => kind switch
    {
        DiagnosticBundleEntryKind.Metadata => "Metadata",
        DiagnosticBundleEntryKind.Log => "Log",
        DiagnosticBundleEntryKind.Config => "Config",
        DiagnosticBundleEntryKind.QuarantinedConfig => "Quarantined",
        DiagnosticBundleEntryKind.LatestReport => "Report",
        _ => "File"
    };

    internal static string FormatByteSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):F2} MB");
    }
}

/// <summary>
/// ViewModel for the pre-export Diagnostic Bundle confirmation dialog listing exact bundled files,
/// offering the default-ON privacy redaction opt-out checkbox, and surfacing any non-fatal file log
/// sink degradation notice.
/// </summary>
public sealed partial class DiagnosticBundleExportDialogViewModel : ObservableObject
{
    private readonly Func<bool, CancellationToken, Task<DiagnosticBundlePreview>>? _refreshPreviewAsync;
    private int _refreshGeneration;
    private bool _isApplyingPreview;

    public DiagnosticBundleExportDialogViewModel(
        DiagnosticBundlePreview initialPreview,
        bool isFileSinkDegraded = false,
        string? fileSinkDegradedReason = null,
        Func<bool, CancellationToken, Task<DiagnosticBundlePreview>>? refreshPreviewAsync = null)
    {
        ArgumentNullException.ThrowIfNull(initialPreview);
        _refreshPreviewAsync = refreshPreviewAsync;

        IsFileSinkDegraded = isFileSinkDegraded;
        FileSinkDegradedNotice = isFileSinkDegraded
            ? BuildFileSinkDegradedNotice(fileSinkDegradedReason)
            : null;

        BundledEntries = new ObservableCollection<DiagnosticBundleEntryItemViewModel>();
        PrivacyNotes = new ObservableCollection<string>();
        ExcludedCategories = new ObservableCollection<string>();

        ApplyPreview(initialPreview);
    }

    public string DialogTitle => "Export Diagnostic Bundle";

    public ObservableCollection<DiagnosticBundleEntryItemViewModel> BundledEntries { get; }

    public ObservableCollection<string> PrivacyNotes { get; }

    public ObservableCollection<string> ExcludedCategories { get; }

    public bool IsFileSinkDegraded { get; }

    public string? FileSinkDegradedNotice { get; }

    [ObservableProperty]
    private bool _redactPaths = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EntrySummaryText))]
    private string _suggestedArchiveFileName = string.Empty;

    [ObservableProperty]
    private bool _isRefreshingPreview;

    [ObservableProperty]
    private bool _latestReportIncluded;

    [ObservableProperty]
    private bool _latestReportTruncated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewError))]
    private string? _previewErrorMessage;

    public bool HasPreviewError => !string.IsNullOrWhiteSpace(PreviewErrorMessage);

    public int EntryCount => BundledEntries.Count;

    public string EntrySummaryText
    {
        get
        {
            var noun = BundledEntries.Count == 1 ? "file" : "files";
            return $"{BundledEntries.Count} {noun} will be packaged into {SuggestedArchiveFileName}";
        }
    }

    public string RedactPathsCheckboxLabel => "Redact local paths, usernames, and machine names (recommended)";

    partial void OnRedactPathsChanged(bool value)
    {
        if (_isApplyingPreview)
        {
            return;
        }

        if (_refreshPreviewAsync is not null)
        {
            ViewModelTaskHelpers.FireAndForgetSafe(() => RefreshPreviewAsync());
        }
        else
        {
            var updatedEntries = BundledEntries
                .Select(e => new DiagnosticBundleEntryItemViewModel(new DiagnosticBundleEntryPreview(
                    e.ArchivePath,
                    e.Kind,
                    e.Description,
                    e.EstimatedBytes,
                    value)))
                .ToArray();

            BundledEntries.Clear();
            foreach (var item in updatedEntries)
            {
                BundledEntries.Add(item);
            }
        }
    }

    public async Task RefreshPreviewAsync(CancellationToken cancellationToken = default)
    {
        if (_refreshPreviewAsync is null)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _refreshGeneration);
        var requestedRedact = RedactPaths;
        IsRefreshingPreview = true;
        PreviewErrorMessage = null;

        try
        {
            var preview = await _refreshPreviewAsync(requestedRedact, cancellationToken);
            if (generation == Volatile.Read(ref _refreshGeneration))
            {
                ApplyPreview(preview);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (generation == Volatile.Read(ref _refreshGeneration))
            {
                PreviewErrorMessage = $"Could not refresh bundle preview: {ex.Message}";
            }
        }
        finally
        {
            if (generation == Volatile.Read(ref _refreshGeneration))
            {
                IsRefreshingPreview = false;
            }
        }
    }

    private void ApplyPreview(DiagnosticBundlePreview preview)
    {
        _isApplyingPreview = true;
        try
        {
            RedactPaths = preview.RedactPaths;
            SuggestedArchiveFileName = preview.SuggestedArchiveFileName;
            LatestReportIncluded = preview.LatestReportIncluded;
            LatestReportTruncated = preview.LatestReportTruncated;

            BundledEntries.Clear();
            foreach (var entry in preview.Entries)
            {
                BundledEntries.Add(new DiagnosticBundleEntryItemViewModel(entry));
            }

            PrivacyNotes.Clear();
            foreach (var note in preview.PrivacyNotes)
            {
                PrivacyNotes.Add(note);
            }

            ExcludedCategories.Clear();
            foreach (var excluded in preview.ExcludedCategories)
            {
                ExcludedCategories.Add(excluded);
            }

            OnPropertyChanged(nameof(EntryCount));
            OnPropertyChanged(nameof(EntrySummaryText));
        }
        finally
        {
            _isApplyingPreview = false;
        }
    }

    private static string BuildFileSinkDegradedNotice(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return "File logging is currently degraded (in-memory log buffer active). On-disk log files included in this Diagnostic Bundle may be incomplete or missing recent events.";
        }

        var trimmed = reason.Trim();
        return $"File logging is currently degraded (in-memory log buffer active). On-disk log files included in this Diagnostic Bundle may be incomplete or missing recent events. Detail: {trimmed}";
    }
}
