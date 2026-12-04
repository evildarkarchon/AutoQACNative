using AutoQACNative.App.ViewModels;
using AutoQACNative.Core.Abstractions;

namespace AutoQACNative.App.Services;

/// <summary>
/// Adapts Core's <see cref="IAppUpdateChecker"/> to <see cref="ISettingsUpdateCheckHandler"/>
/// for Settings -&gt; About &amp; Updates manual checks and dismissal persistence.
/// Strictly notify-only; never downloads or executes release assets.
/// </summary>
public sealed class AppUpdateCheckHandlerAdapter : ISettingsUpdateCheckHandler
{
    private readonly IAppUpdateChecker _updateChecker;

    public AppUpdateCheckHandlerAdapter(IAppUpdateChecker updateChecker)
    {
        _updateChecker = updateChecker ?? throw new ArgumentNullException(nameof(updateChecker));
    }

    public async Task<SettingsUpdateCheckOutcome> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        var result = await _updateChecker.CheckManuallyAsync(cancellationToken);
        return ToSettingsOutcome(result);
    }

    public Task DismissVersionAsync(string version, CancellationToken cancellationToken = default)
        => _updateChecker.DismissVersionAsync(version, cancellationToken);

    async Task<bool> ISettingsUpdateCheckHandler.TryDismissVersionAsync(
        string version,
        CancellationToken cancellationToken)
    {
        await _updateChecker.DismissVersionAsync(version, cancellationToken);
        return true;
    }

    public static SettingsUpdateCheckOutcome ToSettingsOutcome(AppUpdateCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Status switch
        {
            AppUpdateCheckStatus.UpdateAvailable when result.AvailableUpdate is { } release =>
                SettingsUpdateCheckOutcome.UpdateAvailable(
                    latestVersion: release.Version,
                    releaseUrl: release.ReleaseUrl,
                    summary: release.Summary ?? release.Title,
                    isPrerelease: release.IsPrerelease,
                    message: result.StatusMessage),

            AppUpdateCheckStatus.UpToDate =>
                SettingsUpdateCheckOutcome.UpToDate(result.CurrentVersion, result.StatusMessage),

            AppUpdateCheckStatus.RateLimited =>
                SettingsUpdateCheckOutcome.Error(
                    string.IsNullOrWhiteSpace(result.StatusMessage)
                        ? "GitHub API rate limit reached. Please try again later."
                        : result.StatusMessage),

            AppUpdateCheckStatus.Failed =>
                SettingsUpdateCheckOutcome.Error(
                    string.IsNullOrWhiteSpace(result.StatusMessage)
                        ? "Could not check for updates."
                        : result.StatusMessage),

            _ => SettingsUpdateCheckOutcome.Error(
                string.IsNullOrWhiteSpace(result.StatusMessage)
                    ? "Could not check for updates."
                    : result.StatusMessage)
        };
    }

    public static AppUpdateNotification? ToNotification(AppUpdateReleaseInfo? release)
    {
        if (release is null)
        {
            return null;
        }

        return new AppUpdateNotification(
            release.Version,
            release.ReleaseUrl,
            release.Summary ?? release.Title);
    }
}
