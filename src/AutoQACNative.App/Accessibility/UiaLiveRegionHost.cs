using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Threading;

namespace AutoQACNative.App.Accessibility;

/// <summary>
/// Visually hidden Avalonia control hosting dedicated <see cref="AutomationLiveSetting.Polite"/> and
/// <see cref="AutomationLiveSetting.Assertive"/> UIA live regions subscribed to <see cref="IUiaAnnouncementService"/>.
/// </summary>
public sealed class UiaLiveRegionHost : Panel
{
    public static readonly StyledProperty<IUiaAnnouncementService?> ServiceProperty =
        AvaloniaProperty.Register<UiaLiveRegionHost, IUiaAnnouncementService?>(nameof(Service));

    private IUiaAnnouncementService? _subscribedService;

    public UiaLiveRegionHost()
    {
        IsHitTestVisible = false;
        Focusable = false;
        Opacity = 0;
        Width = 1;
        Height = 1;
        ClipToBounds = true;

        PoliteRegion = CreateLiveTextBlock(AutomationLiveSetting.Polite, "UiaLiveRegionPolite");
        AssertiveRegion = CreateLiveTextBlock(AutomationLiveSetting.Assertive, "UiaLiveRegionAssertive");

        Children.Add(PoliteRegion);
        Children.Add(AssertiveRegion);
    }

    public IUiaAnnouncementService? Service
    {
        get => GetValue(ServiceProperty);
        set => SetValue(ServiceProperty, value);
    }

    /// <summary>
    /// Dedicated UIA live-region element for <see cref="AutomationLiveSetting.Polite"/> announcements.
    /// </summary>
    public TextBlock PoliteRegion { get; }

    /// <summary>
    /// Dedicated UIA live-region element for <see cref="AutomationLiveSetting.Assertive"/> announcements.
    /// </summary>
    public TextBlock AssertiveRegion { get; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ServiceProperty && IsAttachedToVisualTree())
        {
            Resubscribe(change.GetNewValue<IUiaAnnouncementService?>());
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Resubscribe(Service);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Resubscribe(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Resubscribe(IUiaAnnouncementService? nextService)
    {
        if (ReferenceEquals(_subscribedService, nextService))
        {
            return;
        }

        if (_subscribedService is not null)
        {
            _subscribedService.Announced -= OnAnnounced;
        }

        _subscribedService = nextService;

        if (_subscribedService is not null)
        {
            _subscribedService.Announced += OnAnnounced;

            if (!string.IsNullOrWhiteSpace(_subscribedService.CurrentPoliteText))
            {
                ApplyAnnouncement(PoliteRegion, _subscribedService.CurrentPoliteText);
            }

            if (!string.IsNullOrWhiteSpace(_subscribedService.CurrentAssertiveText))
            {
                ApplyAnnouncement(AssertiveRegion, _subscribedService.CurrentAssertiveText);
            }
        }
    }

    private void OnAnnounced(object? sender, UiaAnnouncement announcement)
    {
        var target = announcement.Politeness == UiaAnnouncementPoliteness.Assertive
            ? AssertiveRegion
            : PoliteRegion;

        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyAnnouncement(target, announcement.Message);
        }
        else
        {
            Dispatcher.UIThread.Post(() => ApplyAnnouncement(target, announcement.Message));
        }
    }

    private static void ApplyAnnouncement(TextBlock region, string message)
    {
        var previousName = AutomationProperties.GetName(region) ?? string.Empty;
        region.Text = message;
        AutomationProperties.SetName(region, message);

        var peer = ControlAutomationPeer.FromElement(region);
        if (peer is not null)
        {
            // Explicitly raise NameProperty changed so repeated identical announcements still trigger UIA readers.
            peer.RaisePropertyChangedEvent(
                AutomationElementIdentifiers.NameProperty,
                string.Equals(previousName, message, StringComparison.Ordinal) ? string.Empty : previousName,
                message);
        }
    }

    private static TextBlock CreateLiveTextBlock(AutomationLiveSetting liveSetting, string automationId)
    {
        var block = new TextBlock
        {
            IsHitTestVisible = false,
            Focusable = false
        };

        AutomationProperties.SetAutomationId(block, automationId);
        AutomationProperties.SetAccessibilityView(block, AccessibilityView.Control);
        AutomationProperties.SetLiveSetting(block, liveSetting);
        return block;
    }

    private bool IsAttachedToVisualTree() => VisualRoot is not null;
}
