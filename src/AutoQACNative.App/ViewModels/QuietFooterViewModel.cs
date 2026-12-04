using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using AutoQACNative.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Notify-only application update metadata surfaced in the quiet left-rail footer pill slot.
/// </summary>
public sealed record AppUpdateNotification(
    string Version,
    Uri ReleaseUrl,
    string? Summary = null);

/// <summary>
/// Quiet left-rail footer ViewModel displaying active Target Game LOOT repo freshness,
/// manual Check Update action, subdued LOOT diagnostic indicator/tooltip (never escalated
/// to top safety banners), and the quiet dismissible app-update pill slot.
/// </summary>
public sealed partial class QuietFooterViewModel : ObservableObject
{
    private readonly ILootMetadataService _lootMetadataService;
    private readonly ISettingsService _settingsService;
    private readonly IPlatformShellService _platformShellService;
    private readonly TimeProvider _timeProvider;
    private readonly IAppUpdateChecker? _appUpdateChecker;

    private ITargetGameDescriptor? _activeGameDescriptor;
    private string? _activeGameInstallPath;
    private LootMetadataSnapshot? _currentSnapshot;
    private LootDiagnosticWarning? _lastRefreshWarning;
    private string? _lastRefreshErrorDetail;

    public QuietFooterViewModel(
        ILootMetadataService lootMetadataService,
        ISettingsService settingsService,
        IPlatformShellService platformShellService,
        TimeProvider? timeProvider = null,
        IAppUpdateChecker? appUpdateChecker = null)
    {
        _lootMetadataService = lootMetadataService ?? throw new ArgumentNullException(nameof(lootMetadataService));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _platformShellService = platformShellService ?? throw new ArgumentNullException(nameof(platformShellService));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _appUpdateChecker = appUpdateChecker;
    }

    [ObservableProperty]
    private TargetGame? _activeGame;

    [ObservableProperty]
    private string _lootRepositoryDisplay = "LOOT v0.29";

    [ObservableProperty]
    private string _lootSourceSummary = "Not loaded";

    [ObservableProperty]
    private string _lootFreshnessSummary = "Awaiting metadata";

    [ObservableProperty]
    private string? _lastRefreshStatusMessage;

    [ObservableProperty]
    private bool _hasSubduedIssue;

    [ObservableProperty]
    private string? _subduedIssueLabel;

    [ObservableProperty]
    private string? _subduedIssueTooltip;

    [ObservableProperty]
    private bool _isCheckingLootUpdate;

    [ObservableProperty]
    private bool _isRunActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppUpdatePillVisible))]
    [NotifyPropertyChangedFor(nameof(AppUpdatePillLabel))]
    [NotifyPropertyChangedFor(nameof(AppUpdateTooltip))]
    private AppUpdateNotification? _availableAppUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppUpdatePillVisible))]
    private bool _isCurrentAppUpdateDismissed;

    public LootMetadataSnapshot? CurrentSnapshot => _currentSnapshot;

    public event EventHandler<LootMetadataSnapshot?>? SnapshotChanged;

    public event EventHandler<string>? AppUpdateDismissed;

    public bool IsAppUpdatePillVisible => AvailableAppUpdate is not null && !IsCurrentAppUpdateDismissed;

    public string AppUpdatePillLabel => AvailableAppUpdate is { } update
        ? $"Update v{update.Version.TrimStart('v', 'V')} available"
        : string.Empty;

    public string AppUpdateTooltip => AvailableAppUpdate is { } update
        ? (string.IsNullOrWhiteSpace(update.Summary)
            ? $"Open GitHub release page for v{update.Version.TrimStart('v', 'V')} (notify-only; never auto-downloads)."
            : $"{update.Summary} — Click to open the GitHub release page.")
        : string.Empty;

    public string LootFooterAutomationName =>
        $"LOOT metadata status: {LootRepositoryDisplay}, {LootSourceSummary}, {LootFreshnessSummary}" +
        (HasSubduedIssue && !string.IsNullOrWhiteSpace(SubduedIssueLabel) ? $", {SubduedIssueLabel}" : string.Empty);

    public void SetActiveGame(ITargetGameDescriptor? descriptor, string? gameInstallPath = null)
    {
        _activeGameDescriptor = descriptor;
        _activeGameInstallPath = gameInstallPath;
        ActiveGame = descriptor?.Game;
        _lastRefreshWarning = null;
        _lastRefreshErrorDetail = null;
        LastRefreshStatusMessage = null;

        if (descriptor is null)
        {
            LootRepositoryDisplay = "LOOT v0.29";
            LootSourceSummary = "No Target Game";
            LootFreshnessSummary = string.Empty;
            _currentSnapshot = null;
            UpdateSubduedIssueState();
        }
        else
        {
            var coords = descriptor.LootCoordinates;
            LootRepositoryDisplay = $"loot/{coords.RepositoryName} ({coords.MasterlistBranch})";
            LootSourceSummary = "Loading metadata…";
            LootFreshnessSummary = string.Empty;
            _currentSnapshot = null;
            UpdateSubduedIssueState();
        }

        CheckLootUpdateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CurrentSnapshot));
        OnPropertyChanged(nameof(LootFooterAutomationName));
    }

    public void UpdateRunState(bool isRunActive)
    {
        if (IsRunActive == isRunActive)
        {
            return;
        }

        IsRunActive = isRunActive;
        CheckLootUpdateCommand.NotifyCanExecuteChanged();
    }

    public async Task LoadMetadataAsync(CancellationToken cancellationToken = default)
    {
        if (_activeGameDescriptor is null)
        {
            return;
        }

        var targetGame = _activeGameDescriptor.Game;
        var loadOptions = BuildLoadOptions(_settingsService.Current, targetGame);

        try
        {
            var snapshot = await _lootMetadataService
                .LoadAsync(targetGame, loadOptions, cancellationToken);

            // Guard against stale async completion after switching Target Games.
            if (_activeGameDescriptor?.Game != targetGame)
            {
                return;
            }

            ApplySnapshot(snapshot);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_activeGameDescriptor?.Game != targetGame)
            {
                return;
            }

            _lastRefreshErrorDetail = ex.Message;
            LootSourceSummary = "Metadata Unavailable";
            LootFreshnessSummary = "Advisory LOOT load failed";
            UpdateSubduedIssueState();
        }
    }

    public void ApplySnapshot(LootMetadataSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _currentSnapshot = snapshot;
        var source = snapshot.MasterlistSource;
        var branch = string.IsNullOrWhiteSpace(source.Branch) ? "v0.29" : source.Branch;
        LootRepositoryDisplay = $"loot/{source.RepositoryName} ({branch})";
        LootSourceSummary = FormatSourceKind(source.Kind);
        LootFreshnessSummary = FormatFreshness(source);
        UpdateSubduedIssueState();
        OnPropertyChanged(nameof(CurrentSnapshot));
        OnPropertyChanged(nameof(LootFooterAutomationName));
        SnapshotChanged?.Invoke(this, snapshot);
    }

    public void SetAvailableAppUpdate(AppUpdateNotification? notification)
    {
        AvailableAppUpdate = notification;

        if (notification is null)
        {
            IsCurrentAppUpdateDismissed = false;
            return;
        }

        SyncDismissedVersion(_settingsService.Current.DismissedUpdateVersion);
    }

    public void SyncDismissedVersion(string? dismissedVersion)
    {
        if (AvailableAppUpdate is not { } notification)
        {
            IsCurrentAppUpdateDismissed = false;
            return;
        }

        IsCurrentAppUpdateDismissed = !string.IsNullOrWhiteSpace(dismissedVersion)
            && string.Equals(
                dismissedVersion.Trim().TrimStart('v', 'V'),
                notification.Version.Trim().TrimStart('v', 'V'),
                StringComparison.OrdinalIgnoreCase);
    }

    public void MarkAppUpdateDismissed(string version)
    {
        if (AvailableAppUpdate is { } notification
            && !string.IsNullOrWhiteSpace(version)
            && string.Equals(
                version.Trim().TrimStart('v', 'V'),
                notification.Version.Trim().TrimStart('v', 'V'),
                StringComparison.OrdinalIgnoreCase))
        {
            IsCurrentAppUpdateDismissed = true;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCheckLootUpdate))]
    private async Task CheckLootUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (_activeGameDescriptor is null)
        {
            return;
        }

        var targetGame = _activeGameDescriptor.Game;
        var loadOptions = BuildLoadOptions(_settingsService.Current, targetGame);

        IsCheckingLootUpdate = true;
        CheckLootUpdateCommand.NotifyCanExecuteChanged();
        LastRefreshStatusMessage = "Checking LOOT masterlist…";

        try
        {
            var result = await _lootMetadataService
                .RefreshMasterlistAsync(targetGame, force: true, loadOptions, cancellationToken);

            if (_activeGameDescriptor?.Game != targetGame)
            {
                return;
            }

            _lastRefreshWarning = result.Warning;
            _lastRefreshErrorDetail = result.Outcome == LootRefreshOutcome.Failed
                ? (result.Warning?.Message ?? "Unable to reach LOOT masterlist endpoint.")
                : null;

            if (result.Snapshot is not null)
            {
                ApplySnapshot(result.Snapshot);
            }
            else
            {
                UpdateSubduedIssueState();
            }

            LastRefreshStatusMessage = result.Outcome switch
            {
                LootRefreshOutcome.Updated => "LOOT masterlist updated.",
                LootRefreshOutcome.NotModified => "LOOT masterlist is up to date.",
                LootRefreshOutcome.SkippedThrottled => "Recently checked — using cached LOOT metadata.",
                LootRefreshOutcome.SkippedOfflineMode => "Offline — using local LOOT metadata.",
                LootRefreshOutcome.Failed => "Refresh failed — using fallback LOOT metadata.",
                _ => null
            };
        }
        catch (OperationCanceledException)
        {
            LastRefreshStatusMessage = null;
        }
        catch (Exception ex)
        {
            if (_activeGameDescriptor?.Game != targetGame)
            {
                return;
            }

            _lastRefreshErrorDetail = ex.Message;
            LastRefreshStatusMessage = "Refresh failed — using fallback LOOT metadata.";
            UpdateSubduedIssueState();
        }
        finally
        {
            IsCheckingLootUpdate = false;
            CheckLootUpdateCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(LootFooterAutomationName));
        }
    }

    private bool CanCheckLootUpdate() => !IsCheckingLootUpdate && !IsRunActive && _activeGameDescriptor is not null;

    [RelayCommand(CanExecute = nameof(CanOpenAppUpdateRelease))]
    private void OpenAppUpdateRelease()
    {
        if (AvailableAppUpdate is { } update)
        {
            _platformShellService.OpenUrl(update.ReleaseUrl);
        }
    }

    private bool CanOpenAppUpdateRelease() => AvailableAppUpdate is not null;

    [RelayCommand(CanExecute = nameof(CanDismissAppUpdate))]
    private async Task DismissAppUpdateAsync()
    {
        if (AvailableAppUpdate is not { } update)
        {
            return;
        }

        var normalizedVersion = update.Version.Trim().TrimStart('v', 'V');
        if (_appUpdateChecker is not null)
        {
            await _appUpdateChecker.DismissVersionAsync(normalizedVersion);
        }
        else
        {
            await _settingsService
                .UpdateAsync(s => s with { DismissedUpdateVersion = normalizedVersion });
        }

        IsCurrentAppUpdateDismissed = true;
        AppUpdateDismissed?.Invoke(this, normalizedVersion);
    }

    private bool CanDismissAppUpdate() => IsAppUpdatePillVisible;

    partial void OnAvailableAppUpdateChanged(AppUpdateNotification? value)
    {
        OpenAppUpdateReleaseCommand.NotifyCanExecuteChanged();
        DismissAppUpdateCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsCurrentAppUpdateDismissedChanged(bool value)
    {
        DismissAppUpdateCommand.NotifyCanExecuteChanged();
    }

    private LootLoadOptions BuildLoadOptions(AppSettings settings, TargetGame targetGame)
    {
        var gameSettings = settings.GetGameSettings(targetGame);
        return new LootLoadOptions
        {
            GameInstallPath = _activeGameInstallPath,
            CustomUserlistPath = gameSettings.CustomLootUserlistPath,
            EnableUserlist = settings.EnableLootUserlist
        };
    }

    private void UpdateSubduedIssueState()
    {
        var details = new List<string>();
        var hasUserlistIssue = false;

        if (_currentSnapshot is not null)
        {
            foreach (var warning in _currentSnapshot.Warnings)
            {
                if (string.Equals(warning.Code, LootDiagnosticCodes.UserlistLoadFailed, StringComparison.Ordinal)
                    || string.Equals(warning.Code, LootDiagnosticCodes.UserlistNotFound, StringComparison.Ordinal))
                {
                    hasUserlistIssue = true;
                }

                var entry = string.IsNullOrWhiteSpace(warning.FilePath)
                    ? warning.Message
                    : $"{warning.Message} ({warning.FilePath})";
                details.Add(entry);
            }
        }

        if (_lastRefreshWarning is not null)
        {
            var entry = string.IsNullOrWhiteSpace(_lastRefreshWarning.FilePath)
                ? _lastRefreshWarning.Message
                : $"{_lastRefreshWarning.Message} ({_lastRefreshWarning.FilePath})";

            if (!details.Contains(entry, StringComparer.Ordinal))
            {
                details.Add(entry);
            }
        }

        if (!string.IsNullOrWhiteSpace(_lastRefreshErrorDetail)
            && !details.Contains(_lastRefreshErrorDetail, StringComparer.Ordinal))
        {
            details.Add(_lastRefreshErrorDetail);
        }

        var isUnavailable = _currentSnapshot?.MasterlistSource.Kind == LootMasterlistSourceKind.Unavailable;
        if (isUnavailable && details.Count == 0)
        {
            details.Add("No LOOT masterlist source could be loaded.");
        }

        HasSubduedIssue = details.Count > 0 || isUnavailable;

        if (!HasSubduedIssue)
        {
            SubduedIssueLabel = null;
            SubduedIssueTooltip = null;
            return;
        }

        SubduedIssueLabel = isUnavailable
            ? "LOOT unavailable"
            : hasUserlistIssue
                ? "Userlist warning"
                : !string.IsNullOrWhiteSpace(_lastRefreshErrorDetail) || _lastRefreshWarning is not null
                    ? "Update check failed"
                    : "LOOT advisory note";

        details.Add("LOOT metadata is strictly advisory; Quick Auto Clean remains unblocked.");
        SubduedIssueTooltip = string.Join(Environment.NewLine, details);
    }

    private static string FormatSourceKind(LootMasterlistSourceKind kind) => kind switch
    {
        LootMasterlistSourceKind.CachedHttps => "HTTPS Cache",
        LootMasterlistSourceKind.LocalLootDesktop => "Local LOOT",
        LootMasterlistSourceKind.LocalVortex => "Local Vortex",
        LootMasterlistSourceKind.BundledSnapshot => "Bundled Snapshot",
        LootMasterlistSourceKind.Unavailable => "Unavailable",
        _ => "Unknown"
    };

    private string FormatFreshness(LootMasterlistSourceInfo source)
    {
        if (source.Kind == LootMasterlistSourceKind.Unavailable)
        {
            return "No metadata loaded";
        }

        var referenceTimestamp = source.LastCheckedUtc ?? source.LastUpdatedUtc;
        if (referenceTimestamp is { } timestamp)
        {
            var age = _timeProvider.GetUtcNow() - timestamp;
            if (age < TimeSpan.Zero)
            {
                age = TimeSpan.Zero;
            }

            if (age.TotalMinutes < 1)
            {
                return "Fresh · just now";
            }

            if (age.TotalHours < 1)
            {
                return $"Fresh · {(int)age.TotalMinutes}m ago";
            }

            if (age.TotalDays < 1)
            {
                return $"Fresh · {(int)age.TotalHours}h ago";
            }

            return $"Updated {(int)age.TotalDays}d ago";
        }

        if (source.Kind == LootMasterlistSourceKind.BundledSnapshot && !string.IsNullOrWhiteSpace(source.BundledCommitSha))
        {
            var shortSha = source.BundledCommitSha.Length > 7
                ? source.BundledCommitSha[..7]
                : source.BundledCommitSha;
            return $"Snapshot {shortSha}";
        }

        return "Ready";
    }
}
