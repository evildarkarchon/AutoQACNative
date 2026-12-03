namespace AutoQACNative.App.Accessibility;

/// <summary>
/// Screen-reader announcement urgency mapping to UIA <c>AutomationLiveSetting</c>.
/// </summary>
public enum UiaAnnouncementPoliteness
{
    /// <summary>
    /// Non-interrupting announcement (run start, phase/pass changes, run completion summaries, skipped-selection notices).
    /// </summary>
    Polite = 1,

    /// <summary>
    /// Interrupting announcement strictly reserved for fatal safety banners and run failures.
    /// </summary>
    Assertive = 2
}

/// <summary>
/// Immutable UIA live-region announcement payload.
/// </summary>
public sealed record UiaAnnouncement(
    string Message,
    UiaAnnouncementPoliteness Politeness,
    DateTimeOffset TimestampUtc,
    string? Category = null);

/// <summary>
/// Throttled screen-reader announcement coordinator backing UIA live regions.
/// </summary>
public interface IUiaAnnouncementService
{
    string CurrentPoliteText { get; }
    string CurrentAssertiveText { get; }

    event EventHandler<UiaAnnouncement>? Announced;

    void AnnouncePolite(string message, string? category = null, bool bypassThrottle = false);
    void AnnounceAssertive(string message, string? category = null);
    void Announce(string message, UiaAnnouncementPoliteness politeness, string? category = null, bool bypassThrottle = false);

    void FlushPending();
    void Clear();
}
