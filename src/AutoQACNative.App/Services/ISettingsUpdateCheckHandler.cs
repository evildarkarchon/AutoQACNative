namespace AutoQACNative.App.Services;

/// <summary>
/// Outcome category of a manual notify-only application update check initiated from Settings.
/// </summary>
public enum SettingsUpdateCheckStatus
{
    Idle = 0,
    Checking = 1,
    UpdateAvailable = 2,
    UpToDate = 3,
    Error = 4
}

/// <summary>
/// Result returned by <see cref="ISettingsUpdateCheckHandler"/> for manual update checks in
/// Settings -> About &amp; Updates. Notify-only; never triggers downloads or self-updates.
/// </summary>
public sealed record SettingsUpdateCheckOutcome(
    SettingsUpdateCheckStatus Status,
    string Message,
    string? LatestVersion = null,
    Uri? ReleaseUrl = null,
    string? Summary = null,
    bool IsPrerelease = false)
{
    public static SettingsUpdateCheckOutcome UpToDate(string currentVersion, string? message = null)
        => new(
            SettingsUpdateCheckStatus.UpToDate,
            string.IsNullOrWhiteSpace(message)
                ? $"AutoQACNative is up to date (v{currentVersion.Trim().TrimStart('v', 'V')})."
                : message.Trim(),
            LatestVersion: currentVersion);

    public static SettingsUpdateCheckOutcome UpdateAvailable(
        string latestVersion,
        Uri releaseUrl,
        string? summary = null,
        bool isPrerelease = false,
        string? message = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(latestVersion);
        ArgumentNullException.ThrowIfNull(releaseUrl);

        var normalizedVersion = latestVersion.Trim().TrimStart('v', 'V');
        return new SettingsUpdateCheckOutcome(
            SettingsUpdateCheckStatus.UpdateAvailable,
            string.IsNullOrWhiteSpace(message)
                ? $"Update v{normalizedVersion} is available."
                : message.Trim(),
            LatestVersion: normalizedVersion,
            ReleaseUrl: releaseUrl,
            Summary: summary,
            IsPrerelease: isPrerelease);
    }

    public static SettingsUpdateCheckOutcome Error(string message)
        => new(
            SettingsUpdateCheckStatus.Error,
            string.IsNullOrWhiteSpace(message)
                ? "Could not check for updates."
                : message.Trim());
}

/// <summary>
/// Injectable seam decoupling Settings -> About &amp; Updates from the GitHub Releases update-checker
/// service so manual update checking can be wired to <c>IAppUpdateChecker</c> and unit-tested cleanly.
/// </summary>
public interface ISettingsUpdateCheckHandler
{
    Task<SettingsUpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Lightweight delegate adapter implementing <see cref="ISettingsUpdateCheckHandler"/>.
/// </summary>
public sealed class DelegateSettingsUpdateCheckHandler(
    Func<CancellationToken, Task<SettingsUpdateCheckOutcome>> checkFunc) : ISettingsUpdateCheckHandler
{
    private readonly Func<CancellationToken, Task<SettingsUpdateCheckOutcome>> _checkFunc =
        checkFunc ?? throw new ArgumentNullException(nameof(checkFunc));

    public Task<SettingsUpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
        => _checkFunc(cancellationToken);
}
