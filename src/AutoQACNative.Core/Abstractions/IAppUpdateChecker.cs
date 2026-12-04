namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Invocation context controlling throttling and error-reporting semantics for an application update check.
/// </summary>
public enum AppUpdateCheckMode
{
    /// <summary>
    /// Non-blocking launch check: respects <c>CheckForAppUpdatesOnLaunch</c> and the 24-hour throttle window,
    /// and suppresses network/rate-limit/HTTP failures silently.
    /// </summary>
    Launch = 0,

    /// <summary>
    /// User-initiated check from Settings: bypasses launch opt-out and the 24-hour throttle window,
    /// returning concise inline status messages for all outcomes.
    /// </summary>
    Manual = 1
}

/// <summary>
/// Outcome status of a notify-only GitHub Releases application update check.
/// </summary>
public enum AppUpdateCheckStatus
{
    /// <summary>
    /// The GitHub Releases endpoint responded cleanly and no newer release was found.
    /// </summary>
    UpToDate = 0,

    /// <summary>
    /// A newer GitHub Release is available. Inspect <see cref="AppUpdateCheckResult.IsDismissed"/> and
    /// <see cref="AppUpdateCheckResult.ShouldNotify"/> to determine whether the quiet footer pill should be surfaced.
    /// </summary>
    UpdateAvailable = 1,

    /// <summary>
    /// Launch check was skipped because <c>CheckForAppUpdatesOnLaunch</c> is disabled in settings.
    /// </summary>
    SkippedDisabled = 2,

    /// <summary>
    /// Launch check was skipped because the last check occurred within the 24-hour throttle interval.
    /// </summary>
    SkippedThrottled = 3,

    /// <summary>
    /// GitHub API returned a rate-limit response (HTTP 429 or rate-limited HTTP 403).
    /// </summary>
    RateLimited = 4,

    /// <summary>
    /// The check failed due to a network error, timeout, unexpected HTTP status, or invalid response payload.
    /// </summary>
    Failed = 5
}

/// <summary>
/// Immutable notify-only metadata describing an available GitHub Release.
/// Never represents a binary download URL; the UI only opens <see cref="ReleaseUrl"/> in the user's browser.
/// </summary>
public sealed record AppUpdateReleaseInfo(
    string Version,
    string TagName,
    Uri ReleaseUrl,
    string? Title = null,
    string? Summary = null,
    bool IsPrerelease = false,
    DateTimeOffset? PublishedAtUtc = null);

/// <summary>
/// Immutable result returned by <see cref="IAppUpdateChecker"/> for both launch-time and manual checks.
/// </summary>
public sealed record AppUpdateCheckResult(
    AppUpdateCheckStatus Status,
    AppUpdateCheckMode Mode,
    string CurrentVersion,
    bool CurrentBuildIsPrerelease,
    AppUpdateReleaseInfo? AvailableUpdate = null,
    bool IsDismissed = false,
    string? StatusMessage = null,
    DateTimeOffset? CheckedAtUtc = null,
    int? HttpStatusCode = null,
    DateTimeOffset? RateLimitResetUtc = null,
    string? DiagnosticDetail = null)
{
    /// <summary>
    /// True when a newer, non-dismissed release is available and should be surfaced in the quiet footer pill.
    /// </summary>
    public bool ShouldNotify =>
        Status == AppUpdateCheckStatus.UpdateAvailable
        && AvailableUpdate is not null
        && !IsDismissed;

    /// <summary>
    /// True when a launch-mode check encountered a network/rate-limit/HTTP failure that must remain silent in the UI.
    /// </summary>
    public bool IsSilentFailure =>
        Mode == AppUpdateCheckMode.Launch
        && Status is AppUpdateCheckStatus.Failed or AppUpdateCheckStatus.RateLimited;
}

/// <summary>
/// Configuration options for <see cref="IAppUpdateChecker"/>.
/// </summary>
public sealed record AppUpdateCheckerOptions
{
    public const string DefaultRepositoryOwner = "evildarkarchon";
    public const string DefaultRepositoryName = "AutoQACNative";
    public static readonly Uri DefaultApiBaseUri = new("https://api.github.com/", UriKind.Absolute);
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultLaunchThrottleInterval = TimeSpan.FromHours(24);

    public static AppUpdateCheckerOptions Default { get; } = new();

    public string RepositoryOwner { get; init; } = DefaultRepositoryOwner;
    public string RepositoryName { get; init; } = DefaultRepositoryName;
    public Uri ApiBaseUri { get; init; } = DefaultApiBaseUri;
    public TimeSpan Timeout { get; init; } = DefaultTimeout;
    public TimeSpan LaunchThrottleInterval { get; init; } = DefaultLaunchThrottleInterval;

    /// <summary>
    /// Optional explicit SemVer override for the current application build (primarily for tests or custom builds).
    /// When null, the current build version is resolved from the executing application/core assembly metadata.
    /// </summary>
    public string? CurrentVersionOverride { get; init; }
}

/// <summary>
/// Notify-only GitHub Releases application update checker (distinct from LOOT masterlist refresh).
/// Never downloads or executes binaries; strictly checks release metadata and persists throttle/dismissal state.
/// </summary>
public interface IAppUpdateChecker
{
    /// <summary>
    /// Normalized SemVer string of the currently running AutoQACNative build (e.g., "1.0.0" or "1.0.0-beta.1").
    /// </summary>
    string CurrentVersion { get; }

    /// <summary>
    /// True when the currently running build carries a SemVer prerelease identifier.
    /// </summary>
    bool IsPrereleaseBuild { get; }

    /// <summary>
    /// Checks GitHub Releases for a newer version using the specified <paramref name="mode"/>.
    /// </summary>
    Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        AppUpdateCheckMode mode,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Performs a throttled (24-hour), silent-on-failure background update check suitable for application launch.
    /// </summary>
    Task<AppUpdateCheckResult> CheckOnLaunchAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Performs an unthrottled user-initiated update check suitable for the Settings "Check for Updates" button.
    /// </summary>
    Task<AppUpdateCheckResult> CheckManuallyAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists <paramref name="version"/> as <c>DismissedUpdateVersion</c> in settings so the quiet footer pill
    /// remains hidden until a newer release is published.
    /// </summary>
    Task DismissVersionAsync(string version, CancellationToken cancellationToken = default);
}
