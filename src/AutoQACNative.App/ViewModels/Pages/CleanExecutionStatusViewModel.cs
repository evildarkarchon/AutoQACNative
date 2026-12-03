using AutoQACNative.App.Execution;
using AutoQACNative.Core.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Live execution status ViewModel powering the slim batch progress bar on the Clean view.
/// Tracks current plugin index (i / N), active Plugin, QAC Pass 1–3, coarse phase,
/// determinate/indeterminate bar state, atomic non-cancellable commit lock indicator, and Cancel Run.
/// </summary>
public sealed partial class CleanExecutionStatusViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancelRun))]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeLabel))]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    private CleaningMode? _mode;

    [ObservableProperty]
    private bool _isSinglePluginQuickRun;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CounterText))]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    private int _currentPluginNumber;

    [ObservableProperty]
    private int _completedPlugins;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CounterText))]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    private int _totalPlugins;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    private string _activePluginName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseLabel))]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    private CleaningPhase _phase = CleaningPhase.PreFlight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseLabel))]
    [NotifyPropertyChangedFor(nameof(PassDisplayText))]
    [NotifyPropertyChangedFor(nameof(HasPassNumber))]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    private int? _passNumber;

    [ObservableProperty]
    private int _processedRecords;

    [ObservableProperty]
    private int _totalRecords;

    [ObservableProperty]
    private string _phaseDetail = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercent))]
    private double _overallProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveIsIndeterminate))]
    private bool _isIndeterminate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveIsIndeterminate))]
    private bool _isReducedMotionEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhaseLabel))]
    [NotifyPropertyChangedFor(nameof(StatusHeadline))]
    [NotifyPropertyChangedFor(nameof(NonCancellableNotice))]
    [NotifyPropertyChangedFor(nameof(CancelButtonLabel))]
    private bool _isNonCancellable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancelRun))]
    [NotifyPropertyChangedFor(nameof(CancelButtonLabel))]
    private bool _isCancelling;

    public double ProgressPercent => OverallProgress * 100.0;

    /// <summary>
    /// True only when the active phase is indeterminate AND Reduced Motion / High Contrast is off.
    /// Keeps a deterministic progress bar and status text when Reduced Motion or High Contrast is enabled.
    /// </summary>
    public bool EffectiveIsIndeterminate => IsIndeterminate && !IsReducedMotionEnabled;

    public string ModeLabel => Mode is { } activeMode
        ? CleaningRunFormatting.FormatLiveModeLabel(activeMode)
        : "Cleaning";

    public string CounterText => CleaningRunFormatting.FormatBatchCounter(CurrentPluginNumber, TotalPlugins);

    public string PhaseLabel => CleaningRunFormatting.FormatPhaseLabel(
        Phase,
        PassNumber is > 0 ? PassNumber : null,
        IsNonCancellable);

    public string PassDisplayText => CleaningRunFormatting.FormatPassLabel(PassNumber is > 0 ? PassNumber : null);

    public bool HasPassNumber => PassNumber is > 0;

    public string NonCancellableNotice => IsNonCancellable
        ? "Committing cleaned Plugin atomically — cancellation waits until commit completes."
        : string.Empty;

    public string CancelButtonLabel => IsNonCancellable
        ? "Committing…"
        : (IsCancelling ? "Cancelling…" : "Cancel Run");

    public bool CanCancelRun => IsActive && !IsCancelling;

    public string StatusHeadline
    {
        get
        {
            if (!IsActive)
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(ActivePluginName))
            {
                return $"{ModeLabel} {CounterText} · {PhaseLabel}";
            }

            return $"{ModeLabel} {CounterText} · {ActivePluginName} · {PhaseLabel}";
        }
    }

    public event EventHandler? CancelRunRequested;

    public void BeginRun(CleaningMode mode, int totalPlugins, bool isSinglePluginQuickRun = false)
    {
        var safeTotal = Math.Max(0, totalPlugins);
        IsActive = true;
        Mode = mode;
        IsSinglePluginQuickRun = isSinglePluginQuickRun;
        TotalPlugins = safeTotal;
        CompletedPlugins = 0;
        CurrentPluginNumber = safeTotal > 0 ? 1 : 0;
        ActivePluginName = string.Empty;
        Phase = CleaningPhase.PreFlight;
        PassNumber = null;
        ProcessedRecords = 0;
        TotalRecords = 0;
        PhaseDetail = string.Empty;
        OverallProgress = 0.0;
        IsIndeterminate = false;
        IsNonCancellable = false;
        IsCancelling = false;
        CancelRunCommand.NotifyCanExecuteChanged();
    }

    public void ApplyProgressEvent(CleaningProgressEvent progressEvent)
    {
        ArgumentNullException.ThrowIfNull(progressEvent);

        if (!IsActive)
        {
            return;
        }

        TotalPlugins = progressEvent.TotalPlugins;
        CompletedPlugins = progressEvent.CompletedPlugins;
        OverallProgress = CleaningRunFormatting.ClampProgressFraction(progressEvent.OverallProgress);
        Phase = progressEvent.Phase;
        IsIndeterminate = progressEvent.IsIndeterminate;
        IsNonCancellable = progressEvent.IsNonCancellable || progressEvent.Phase == CleaningPhase.Committing;

        switch (progressEvent)
        {
            case PreFlightProgressEvent preFlight:
                PassNumber = null;
                ProcessedRecords = preFlight.InspectedHeaders;
                TotalRecords = preFlight.TotalHeadersToInspect;
                PhaseDetail = preFlight.Message;
                break;

            case PluginStartedProgressEvent started:
                ActivePluginName = started.Plugin.FileName;
                CurrentPluginNumber = ClampIndex(started.PluginIndex + 1, progressEvent.TotalPlugins);
                PassNumber = null;
                ProcessedRecords = 0;
                TotalRecords = 0;
                PhaseDetail = string.Empty;
                break;

            case PluginPhaseProgressEvent phaseEvent:
                ActivePluginName = phaseEvent.Plugin.FileName;
                CurrentPluginNumber = ClampIndex(phaseEvent.PluginIndex + 1, progressEvent.TotalPlugins);
                PassNumber = phaseEvent.PassNumber;
                ProcessedRecords = phaseEvent.Processed;
                TotalRecords = phaseEvent.Total;
                PhaseDetail = phaseEvent.Detail ?? string.Empty;
                break;

            case PluginCompletedProgressEvent completed:
                ActivePluginName = completed.Result.Plugin.FileName;
                CurrentPluginNumber = ClampIndex(completed.CompletedPlugins, progressEvent.TotalPlugins);
                PassNumber = null;
                ProcessedRecords = 0;
                TotalRecords = 0;
                PhaseDetail = CleanQueuePluginRowViewModel.FormatOutcomeDetail(completed.Result);
                break;

            case RunCompletedProgressEvent:
                CurrentPluginNumber = ClampIndex(progressEvent.CompletedPlugins, progressEvent.TotalPlugins);
                PassNumber = null;
                IsIndeterminate = false;
                IsNonCancellable = false;
                break;
        }

        CancelRunCommand.NotifyCanExecuteChanged();
    }

    public void MarkCancelling()
    {
        if (!IsActive)
        {
            return;
        }

        IsCancelling = true;
        CancelRunCommand.NotifyCanExecuteChanged();
    }

    public void CompleteRun()
    {
        IsActive = false;
        Mode = null;
        IsSinglePluginQuickRun = false;
        CurrentPluginNumber = 0;
        CompletedPlugins = 0;
        TotalPlugins = 0;
        ActivePluginName = string.Empty;
        Phase = CleaningPhase.PreFlight;
        PassNumber = null;
        ProcessedRecords = 0;
        TotalRecords = 0;
        PhaseDetail = string.Empty;
        OverallProgress = 0.0;
        IsIndeterminate = false;
        IsNonCancellable = false;
        IsCancelling = false;
        CancelRunCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCancelRun))]
    private void CancelRun()
    {
        CancelRunRequested?.Invoke(this, EventArgs.Empty);
    }

    private static int ClampIndex(int index, int total)
    {
        if (total <= 0)
        {
            return 0;
        }

        return Math.Clamp(index, 1, total);
    }
}
