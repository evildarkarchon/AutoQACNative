using System.Globalization;
using AutoQACNative.App.Services;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Presentation and decision ViewModel for the Backups restore confirmation dialog.
/// Verifies backup preCleanCrc32 integrity first, batches path-mismatch / missing-file /
/// CRC-32 drift warnings into one dialog, and exposes the non-blocking Master-dependent
/// advisory checkbox when single-restoring a Master with same-run cleaned dependents.
/// </summary>
public sealed partial class BackupRestoreDialogViewModel : ObservableObject
{
    public BackupRestoreDialogViewModel(BackupRestoreDialogRequest request)
    {
        Request = request ?? throw new ArgumentNullException(nameof(request));
        MasterDependentCheckboxLabel = BuildMasterDependentCheckboxLabel(request.DependentPlugins);
        MasterDependentAdvisorySummary = string.Join(
            Environment.NewLine,
            request.PrimaryPlan.MasterDependentAdvisories
                .Select(static advisory => advisory.Message)
                .Where(static message => !string.IsNullOrWhiteSpace(message))
                .Distinct(StringComparer.Ordinal));

        RecomputeDerivedState();
    }

    public BackupRestoreDialogRequest Request { get; }

    [ObservableProperty]
    private bool _includeMasterDependents;

    public bool HasMasterDependentAdvisory
        => Request.HasMasterDependentAdvisories && Request.PrimaryPlan.CanRestoreAny;

    public string MasterDependentCheckboxLabel { get; }

    public string MasterDependentAdvisorySummary { get; }

    public BackupRestorePlan EffectivePlan
        => IncludeMasterDependents && Request.ExpandedDependentsPlan is not null
            ? Request.ExpandedDependentsPlan
            : Request.PrimaryPlan;

    public string DialogTitle { get; private set; } = string.Empty;

    public string LeadMessage { get; private set; } = string.Empty;

    public bool CanRestoreAny { get; private set; }

    public bool HasIntegrityFailures { get; private set; }

    public bool HasTargetAccessErrors { get; private set; }

    public bool HasBatchedWarnings { get; private set; }

    public bool RequiresWarningConfirmation { get; private set; }

    public string PrimaryButtonText { get; private set; } = "Restore Backup";

    public IReadOnlyList<string> IntegrityFailureMessages { get; private set; } = Array.Empty<string>();

    public IReadOnlyList<string> TargetAccessErrorMessages { get; private set; } = Array.Empty<string>();

    public IReadOnlyList<string> BatchedWarningMessages { get; private set; } = Array.Empty<string>();

    partial void OnIncludeMasterDependentsChanged(bool value)
    {
        RecomputeDerivedState();
        OnPropertyChanged(nameof(EffectivePlan));
        OnPropertyChanged(nameof(DialogTitle));
        OnPropertyChanged(nameof(LeadMessage));
        OnPropertyChanged(nameof(CanRestoreAny));
        OnPropertyChanged(nameof(HasIntegrityFailures));
        OnPropertyChanged(nameof(HasTargetAccessErrors));
        OnPropertyChanged(nameof(HasBatchedWarnings));
        OnPropertyChanged(nameof(RequiresWarningConfirmation));
        OnPropertyChanged(nameof(PrimaryButtonText));
        OnPropertyChanged(nameof(IntegrityFailureMessages));
        OnPropertyChanged(nameof(TargetAccessErrorMessages));
        OnPropertyChanged(nameof(BatchedWarningMessages));
    }

    public BackupRestoreConfirmationOptions BuildConfirmationOptions()
    {
        var plan = EffectivePlan;

        var hasPathMismatch = plan.IsDataPathMismatch
            || plan.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.DataPathMismatch)
            || plan.Items.Any(static i => i.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.DataPathMismatch));

        var hasMissingTarget = plan.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.TargetFileMissing)
            || plan.Items.Any(static i => i.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.TargetFileMissing));

        var hasDrift = plan.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.Crc32Drift)
            || plan.Items.Any(static i => i.Warnings.Any(static w => w.Kind == BackupRestoreWarningKind.Crc32Drift));

        return new BackupRestoreConfirmationOptions
        {
            AllowDataPathMismatch = hasPathMismatch,
            AllowMissingTarget = hasMissingTarget,
            AllowOverwriteDrifted = hasDrift
        };
    }

    public IReadOnlyList<PluginKey>? BuildSelectedPlugins()
    {
        if (!Request.IsSinglePluginRestore)
        {
            return null;
        }

        if (IncludeMasterDependents)
        {
            if (Request.ExpandedDependentsPlan is { Items.Count: > 0 } expanded)
            {
                return expanded.Items
                    .Select(static item => item.Entry.Plugin)
                    .Distinct()
                    .ToArray();
            }

            var selected = new HashSet<PluginKey>();
            foreach (var item in Request.PrimaryPlan.Items)
            {
                selected.Add(item.Entry.Plugin);
            }

            foreach (var dependent in Request.DependentPlugins)
            {
                selected.Add(dependent);
            }

            var ordered = new List<PluginKey>(selected.Count);
            foreach (var entry in Request.PrimaryPlan.Manifest.Plugins)
            {
                if (selected.Remove(entry.Plugin))
                {
                    ordered.Add(entry.Plugin);
                }
            }

            foreach (var remaining in selected)
            {
                ordered.Add(remaining);
            }

            return ordered;
        }

        return Request.PrimaryPlan.Items
            .Select(static item => item.Entry.Plugin)
            .Distinct()
            .ToArray();
    }

    public BackupRestoreDialogResult BuildConfirmedResult()
        => new(
            ConfirmationOptions: BuildConfirmationOptions(),
            IncludeMasterDependents: IncludeMasterDependents,
            SelectedPlugins: BuildSelectedPlugins());

    private void RecomputeDerivedState()
    {
        var plan = EffectivePlan;
        var restorableCount = plan.Items.Count(static i => i.BackupIntegrityValid && !i.HasTargetAccessError && !i.IsNoOp);
        var noOpCount = plan.Items.Count(static i => i.IsNoOp);

        IntegrityFailureMessages = CollectIntegrityFailureMessages(plan);
        TargetAccessErrorMessages = CollectTargetAccessErrors(plan);
        BatchedWarningMessages = CollectBatchedWarnings(plan);

        CanRestoreAny = plan.CanRestoreAny;
        HasIntegrityFailures = IntegrityFailureMessages.Count > 0;
        HasTargetAccessErrors = TargetAccessErrorMessages.Count > 0;
        HasBatchedWarnings = BatchedWarningMessages.Count > 0;
        RequiresWarningConfirmation = plan.RequiresConfirmation || HasBatchedWarnings;
        PrimaryButtonText = RequiresWarningConfirmation ? "Restore Anyway" : "Restore Backup";

        if (!CanRestoreAny)
        {
            if (HasIntegrityFailures)
            {
                DialogTitle = "Backup Restore Blocked";
                LeadMessage = Request.IsSinglePluginRestore && !IncludeMasterDependents
                    ? "Backup pre-clean CRC-32 integrity verification failed. Restore is refused to protect your Data folder."
                    : "Backup pre-clean CRC-32 integrity verification failed for all Plugins in this selection. Restore cannot proceed safely.";
            }
            else if (HasTargetAccessErrors)
            {
                DialogTitle = "Backup Restore Blocked";
                LeadMessage = "Target Plugin file(s) in the active Data directory cannot be accessed (locked or permission denied).";
            }
            else
            {
                DialogTitle = "Backup Already Restored";
                LeadMessage = Request.IsSinglePluginRestore && !IncludeMasterDependents && plan.Items.Count == 1
                    ? $"'{plan.Items[0].Entry.PluginFileName}' already matches the pre-clean original ({plan.Items[0].Entry.FormattedPreCleanCrc32}) in '{plan.ActiveDataDirectory}'."
                    : $"All selected backed-up Plugins already match their pre-clean CRC-32 in '{plan.ActiveDataDirectory}'.";
            }

            return;
        }

        if (Request.IsSinglePluginRestore)
        {
            if (IncludeMasterDependents)
            {
                DialogTitle = "Restore Master & Dependent Plugins?";
            }
            else
            {
                var pluginName = plan.Items.FirstOrDefault()?.Entry.PluginFileName ?? "Plugin";
                DialogTitle = $"Restore {pluginName}?";
            }
        }
        else
        {
            DialogTitle = "Undo Whole Run (Restore Backup)?";
        }

        var noun = restorableCount == 1 ? "Plugin" : "Plugins";
        var lead = string.Create(
            CultureInfo.InvariantCulture,
            $"Restore {restorableCount} {noun} from Backup into '{plan.ActiveDataDirectory}'?");

        if (noOpCount > 0)
        {
            lead += string.Create(
                CultureInfo.InvariantCulture,
                $" ({noOpCount} already match pre-clean CRC-32 and will be skipped.)");
        }

        LeadMessage = lead;
    }

    private static IReadOnlyList<string> CollectIntegrityFailureMessages(BackupRestorePlan plan)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var messages = new List<string>();

        foreach (var item in plan.Items)
        {
            if (!item.HasIntegrityFailure)
            {
                continue;
            }

            var integrityWarning = item.Warnings.FirstOrDefault(
                static w => w.Kind == BackupRestoreWarningKind.BackupIntegrityFailed);

            var message = !string.IsNullOrWhiteSpace(integrityWarning?.Message)
                ? integrityWarning.Message
                : $"{item.Entry.PluginFileName}: Backup pre-clean CRC-32 verification failed (expected {item.Entry.FormattedPreCleanCrc32}).";

            if (seen.Add(message))
            {
                messages.Add(message);
            }
        }

        return messages;
    }

    private static IReadOnlyList<string> CollectTargetAccessErrors(BackupRestorePlan plan)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var messages = new List<string>();

        foreach (var item in plan.Items)
        {
            if (item.HasTargetAccessError && seen.Add(item.TargetAccessError!))
            {
                messages.Add(item.TargetAccessError!);
            }
        }

        return messages;
    }

    private static IReadOnlyList<string> CollectBatchedWarnings(BackupRestorePlan plan)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var messages = new List<string>();

        foreach (var warning in plan.Warnings)
        {
            if (warning.Kind == BackupRestoreWarningKind.BackupIntegrityFailed)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(warning.Message) && seen.Add(warning.Message))
            {
                messages.Add(warning.Message);
            }
        }

        foreach (var item in plan.Items)
        {
            foreach (var warning in item.Warnings)
            {
                if (warning.Kind == BackupRestoreWarningKind.BackupIntegrityFailed)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(warning.Message) && seen.Add(warning.Message))
                {
                    messages.Add(warning.Message);
                }
            }
        }

        return messages;
    }

    private static string BuildMasterDependentCheckboxLabel(IReadOnlyList<PluginKey> dependents)
    {
        if (dependents.Count == 0)
        {
            return string.Empty;
        }

        var names = string.Join(", ", dependents.Select(static p => p.FileName));
        return dependents.Count == 1
            ? $"Also restore same-run dependent Plugin ({names})"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Also restore {dependents.Count} same-run dependent Plugins ({names})");
    }
}
