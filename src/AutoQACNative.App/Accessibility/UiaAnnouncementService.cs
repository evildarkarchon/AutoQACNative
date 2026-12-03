namespace AutoQACNative.App.Accessibility;

/// <summary>
/// Coalesces rapid <see cref="UiaAnnouncementPoliteness.Polite"/> updates while delivering
/// <see cref="UiaAnnouncementPoliteness.Assertive"/> errors and explicit completions promptly.
/// </summary>
public sealed class UiaAnnouncementService : IUiaAnnouncementService, IDisposable
{
    public static readonly TimeSpan DefaultPoliteThrottleInterval = TimeSpan.FromMilliseconds(750);

    private readonly TimeSpan _politeThrottleInterval;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();

    private ITimer? _pendingPoliteTimer;
    private PendingPoliteAnnouncement? _pendingPolite;
    private DateTimeOffset? _lastPoliteEmittedUtc;
    private string _currentPoliteText = string.Empty;
    private string _currentAssertiveText = string.Empty;
    private bool _disposed;

    public UiaAnnouncementService(
        TimeSpan? politeThrottleInterval = null,
        TimeProvider? timeProvider = null)
    {
        var interval = politeThrottleInterval ?? DefaultPoliteThrottleInterval;
        if (interval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(politeThrottleInterval),
                interval,
                "Polite throttle interval cannot be negative.");
        }

        _politeThrottleInterval = interval;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string CurrentPoliteText
    {
        get
        {
            lock (_sync)
            {
                return _currentPoliteText;
            }
        }
    }

    public string CurrentAssertiveText
    {
        get
        {
            lock (_sync)
            {
                return _currentAssertiveText;
            }
        }
    }

    public event EventHandler<UiaAnnouncement>? Announced;

    public void AnnouncePolite(string message, string? category = null, bool bypassThrottle = false)
        => Announce(message, UiaAnnouncementPoliteness.Polite, category, bypassThrottle);

    public void AnnounceAssertive(string message, string? category = null)
        => Announce(message, UiaAnnouncementPoliteness.Assertive, category, bypassThrottle: true);

    public void Announce(
        string message,
        UiaAnnouncementPoliteness politeness,
        string? category = null,
        bool bypassThrottle = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var normalized = message.Trim();
        UiaAnnouncement? immediateAnnouncement = null;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();

            if (politeness == UiaAnnouncementPoliteness.Assertive)
            {
                _currentAssertiveText = normalized;
                immediateAnnouncement = new UiaAnnouncement(normalized, politeness, now, category);
            }
            else if (bypassThrottle
                || _politeThrottleInterval == TimeSpan.Zero
                || _lastPoliteEmittedUtc is null
                || (now - _lastPoliteEmittedUtc.Value) >= _politeThrottleInterval)
            {
                ClearPendingPoliteLocked();
                _lastPoliteEmittedUtc = now;
                _currentPoliteText = normalized;
                immediateAnnouncement = new UiaAnnouncement(normalized, UiaAnnouncementPoliteness.Polite, now, category);
            }
            else
            {
                var remaining = _politeThrottleInterval - (now - _lastPoliteEmittedUtc.Value);
                if (remaining < TimeSpan.Zero)
                {
                    remaining = TimeSpan.Zero;
                }

                _pendingPolite = new PendingPoliteAnnouncement(normalized, category);
                SchedulePendingTimerLocked(remaining);
            }
        }

        if (immediateAnnouncement is not null)
        {
            Announced?.Invoke(this, immediateAnnouncement);
        }
    }

    public void FlushPending()
    {
        UiaAnnouncement? flushed = null;

        lock (_sync)
        {
            if (_disposed || _pendingPolite is null)
            {
                return;
            }

            var pending = _pendingPolite;
            ClearPendingPoliteLocked();

            var now = _timeProvider.GetUtcNow();
            _lastPoliteEmittedUtc = now;
            _currentPoliteText = pending.Message;
            flushed = new UiaAnnouncement(pending.Message, UiaAnnouncementPoliteness.Polite, now, pending.Category);
        }

        if (flushed is not null)
        {
            Announced?.Invoke(this, flushed);
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            ClearPendingPoliteLocked();
            _currentPoliteText = string.Empty;
            _currentAssertiveText = string.Empty;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _pendingPolite = null;
            _pendingPoliteTimer?.Dispose();
            _pendingPoliteTimer = null;
        }
    }

    private void SchedulePendingTimerLocked(TimeSpan dueTime)
    {
        if (_pendingPoliteTimer is null)
        {
            _pendingPoliteTimer = _timeProvider.CreateTimer(
                static state => ((UiaAnnouncementService)state!).FlushPending(),
                this,
                dueTime,
                Timeout.InfiniteTimeSpan);
        }
        else
        {
            _pendingPoliteTimer.Change(dueTime, Timeout.InfiniteTimeSpan);
        }
    }

    private void ClearPendingPoliteLocked()
    {
        _pendingPolite = null;
        _pendingPoliteTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private sealed record PendingPoliteAnnouncement(string Message, string? Category);
}
