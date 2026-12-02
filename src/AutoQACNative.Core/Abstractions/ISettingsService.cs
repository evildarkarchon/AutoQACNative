using AutoQACNative.Core.Settings;

namespace AutoQACNative.Core.Abstractions;

/// <summary>
/// Non-fatal warning surfaced when a corrupt or unsupported settings.json file was quarantined.
/// </summary>
public sealed record SettingsLoadWarning(
    string OriginalPath,
    string QuarantinedPath,
    string Reason);

/// <summary>
/// Result of loading settings.json from disk.
/// </summary>
public sealed record SettingsLoadResult(
    AppSettings Settings,
    SettingsLoadWarning? Warning = null);

/// <summary>
/// Atomic JSON settings persistence service for &lt;AppConfigRoot&gt;\settings.json.
/// </summary>
public interface ISettingsService
{
    AppSettings Current { get; }
    SettingsLoadWarning? LastLoadWarning { get; }

    event EventHandler<AppSettings>? SettingsChanged;

    Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
    Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> updater, CancellationToken cancellationToken = default);
}
