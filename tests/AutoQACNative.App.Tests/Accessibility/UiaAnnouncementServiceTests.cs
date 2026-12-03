using AutoQACNative.App.Accessibility;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Accessibility;

public sealed class UiaAnnouncementServiceTests
{
    [Fact]
    public void AnnouncePolite_EmitsFirstImmediatelyAndCoalescesRapidUpdatesWithinThrottleWindow()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        using var service = new UiaAnnouncementService(
            politeThrottleInterval: TimeSpan.FromMilliseconds(500),
            timeProvider: clock);

        var received = new List<UiaAnnouncement>();
        service.Announced += (_, announcement) => received.Add(announcement);

        service.AnnouncePolite("Cleaning Queue started: 5 Plugins.");
        received.Count.ShouldBe(1);
        received[0].Message.ShouldBe("Cleaning Queue started: 5 Plugins.");
        received[0].Politeness.ShouldBe(UiaAnnouncementPoliteness.Polite);
        service.CurrentPoliteText.ShouldBe("Cleaning Queue started: 5 Plugins.");

        // Rapid progress updates inside the 500 ms window are coalesced.
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.AnnouncePolite("Plugin 1 of 5: Pass 1");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.AnnouncePolite("Plugin 1 of 5: Pass 2");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.AnnouncePolite("Plugin 1 of 5: Pass 3");

        received.Count.ShouldBe(1);

        // Once the throttle window elapses, only the latest coalesced message is emitted.
        clock.Advance(TimeSpan.FromMilliseconds(200));

        received.Count.ShouldBe(2);
        received[1].Message.ShouldBe("Plugin 1 of 5: Pass 3");
        received[1].Politeness.ShouldBe(UiaAnnouncementPoliteness.Polite);
        service.CurrentPoliteText.ShouldBe("Plugin 1 of 5: Pass 3");
    }

    [Fact]
    public void AnnounceAssertive_AlwaysDeliversImmediatelyWithoutThrottling()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        using var service = new UiaAnnouncementService(
            politeThrottleInterval: TimeSpan.FromSeconds(2),
            timeProvider: clock);

        var received = new List<UiaAnnouncement>();
        service.Announced += (_, announcement) => received.Add(announcement);

        service.AnnouncePolite("Starting run");
        clock.Advance(TimeSpan.FromMilliseconds(50));
        service.AnnounceAssertive("Run failed: Plugin.esp is read-only.");
        clock.Advance(TimeSpan.FromMilliseconds(50));
        service.AnnounceAssertive("Corrupt skiplist.json detected.");

        received.Count.ShouldBe(3);
        received[1].Politeness.ShouldBe(UiaAnnouncementPoliteness.Assertive);
        received[1].Message.ShouldBe("Run failed: Plugin.esp is read-only.");
        received[2].Politeness.ShouldBe(UiaAnnouncementPoliteness.Assertive);
        received[2].Message.ShouldBe("Corrupt skiplist.json detected.");
        service.CurrentAssertiveText.ShouldBe("Corrupt skiplist.json detected.");
    }

    [Fact]
    public void AnnouncePolite_WithBypassThrottle_EmitsImmediatelyAndClearsStalePendingUpdate()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        using var service = new UiaAnnouncementService(
            politeThrottleInterval: TimeSpan.FromSeconds(1),
            timeProvider: clock);

        var received = new List<UiaAnnouncement>();
        service.Announced += (_, announcement) => received.Add(announcement);

        service.AnnouncePolite("Cleaning Plugin 1 of 3");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.AnnouncePolite("Cleaning Plugin 2 of 3"); // throttled/pending
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.AnnouncePolite("Cleaning complete: 3 Cleaned.", bypassThrottle: true);

        received.Select(static r => r.Message).ShouldBe(
        [
            "Cleaning Plugin 1 of 3",
            "Cleaning complete: 3 Cleaned."
        ]);

        // Advancing past original window must NOT emit stale "Cleaning Plugin 2 of 3".
        clock.Advance(TimeSpan.FromSeconds(2));
        received.Count.ShouldBe(2);
    }

    [Fact]
    public void Announce_IgnoresWhitespaceMessagesAndTrimValidMessages()
    {
        using var service = new UiaAnnouncementService();
        var received = new List<UiaAnnouncement>();
        service.Announced += (_, announcement) => received.Add(announcement);

        service.AnnouncePolite("   ");
        service.AnnounceAssertive(string.Empty);
        service.AnnouncePolite("  Dry Run complete  ");

        received.Count.ShouldBe(1);
        received[0].Message.ShouldBe("Dry Run complete");
    }

    [AvaloniaFact]
    public void UiaLiveRegionHost_ExposesDedicatedPoliteAndAssertiveLiveRegionsInHeadlessTree()
    {
        using var service = new UiaAnnouncementService();
        var host = new UiaLiveRegionHost
        {
            Service = service
        };

        var window = new Window
        {
            Content = new Grid
            {
                Children = { host }
            }
        };

        window.Show();
        try
        {
            AutomationProperties.GetLiveSetting(host.PoliteRegion).ShouldBe(AutomationLiveSetting.Polite);
            AutomationProperties.GetLiveSetting(host.AssertiveRegion).ShouldBe(AutomationLiveSetting.Assertive);
            AutomationProperties.GetAccessibilityView(host.PoliteRegion).ShouldBe(AccessibilityView.Control);
            AutomationProperties.GetAccessibilityView(host.AssertiveRegion).ShouldBe(AccessibilityView.Control);

            var politePeer = ControlAutomationPeer.CreatePeerForElement(host.PoliteRegion);
            var assertivePeer = ControlAutomationPeer.CreatePeerForElement(host.AssertiveRegion);

            var politeEvents = new List<string?>();
            var assertiveEvents = new List<string?>();

            politePeer.PropertyChanged += (_, args) =>
            {
                if (args.Property == AutomationElementIdentifiers.NameProperty)
                {
                    politeEvents.Add(args.NewValue as string);
                }
            };

            assertivePeer.PropertyChanged += (_, args) =>
            {
                if (args.Property == AutomationElementIdentifiers.NameProperty)
                {
                    assertiveEvents.Add(args.NewValue as string);
                }
            };

            service.AnnouncePolite("Skipped Hard-Blocked Master Skyrim.esm", bypassThrottle: true);
            service.AnnouncePolite("Skipped Hard-Blocked Master Skyrim.esm", bypassThrottle: true);
            service.AnnounceAssertive("Backups are disabled for in-place cleaning.");

            AutomationProperties.GetName(host.PoliteRegion).ShouldBe("Skipped Hard-Blocked Master Skyrim.esm");
            AutomationProperties.GetName(host.AssertiveRegion).ShouldBe("Backups are disabled for in-place cleaning.");
            politeEvents.Count(static e => e == "Skipped Hard-Blocked Master Skyrim.esm").ShouldBeGreaterThanOrEqualTo(2);
            assertiveEvents.ShouldContain("Backups are disabled for in-place cleaning.");
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void Dispose_CancelsPendingThrottledPoliteAnnouncement()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        var service = new UiaAnnouncementService(
            politeThrottleInterval: TimeSpan.FromMilliseconds(500),
            timeProvider: clock);

        var received = new List<UiaAnnouncement>();
        service.Announced += (_, announcement) => received.Add(announcement);

        service.AnnouncePolite("Initial");
        clock.Advance(TimeSpan.FromMilliseconds(100));
        service.AnnouncePolite("Pending that must not fire after dispose");

        service.Dispose();
        clock.Advance(TimeSpan.FromSeconds(2));

        received.Count.ShouldBe(1);
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta)
        {
            _now = _now.Add(delta);
            foreach (var timer in _timers.ToArray())
            {
                timer.CheckAndFire(_now);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        private void Remove(ManualTimer timer) => _timers.Remove(timer);

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private DateTimeOffset? _nextDue;
            private TimeSpan _period;
            private bool _disposed;

            public ManualTimer(
                ManualTimeProvider owner,
                TimerCallback callback,
                object? state,
                TimeSpan dueTime,
                TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                Change(dueTime, period);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (_disposed)
                {
                    return false;
                }

                _period = period;
                _nextDue = dueTime == Timeout.InfiniteTimeSpan
                    ? null
                    : _owner.GetUtcNow().Add(dueTime);
                return true;
            }

            public void CheckAndFire(DateTimeOffset now)
            {
                if (_disposed || _nextDue is null || now < _nextDue.Value)
                {
                    return;
                }

                _nextDue = _period == Timeout.InfiniteTimeSpan || _period <= TimeSpan.Zero
                    ? null
                    : now.Add(_period);

                _callback(_state);
            }

            public void Dispose()
            {
                _disposed = true;
                _nextDue = null;
                _owner.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
