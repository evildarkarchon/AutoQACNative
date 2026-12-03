using AutoQACNative.App.Input;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests.Input;

public sealed class WorkbenchLandmarkCyclerTests
{
    [AvaloniaFact]
    public void Cycle_MovesForwardAndBackwardAcrossVisibleEnabledLandmarksAndSkipsHiddenPanes()
    {
        var navButton = new Button { Content = "Clean" };
        var ribbonButton = new Button { Content = "Dry Run" };
        var mainButton = new Button { Content = "Queue" };
        var inspectorButton = new Button { Content = "Inspector", IsVisible = false };
        var logButton = new Button { Content = "Log" };

        var window = new Window
        {
            Content = new StackPanel
            {
                Children = { navButton, ribbonButton, mainButton, inspectorButton, logButton }
            }
        };

        var cycler = new WorkbenchLandmarkCycler();
        cycler.RegisterLandmark(WorkbenchLandmarkId.LeftRail, navButton);
        cycler.RegisterLandmark(WorkbenchLandmarkId.TopRibbon, ribbonButton);
        cycler.RegisterLandmark(WorkbenchLandmarkId.MainContent, mainButton);
        cycler.RegisterLandmark(WorkbenchLandmarkId.Inspector, inspectorButton);
        cycler.RegisterLandmark(WorkbenchLandmarkId.LiveLogDrawer, logButton);

        window.Show();
        try
        {
            cycler.Cycle(forward: true).ShouldBeTrue();
            navButton.IsFocused.ShouldBeTrue();

            cycler.Cycle(forward: true).ShouldBeTrue();
            ribbonButton.IsFocused.ShouldBeTrue();

            cycler.Cycle(forward: true).ShouldBeTrue();
            mainButton.IsFocused.ShouldBeTrue();

            // Inspector is hidden, so F6 skips directly to Live Log Drawer
            cycler.Cycle(forward: true).ShouldBeTrue();
            logButton.IsFocused.ShouldBeTrue();

            // Wraps back to Left Rail
            cycler.Cycle(forward: true).ShouldBeTrue();
            navButton.IsFocused.ShouldBeTrue();

            // Shift+F6 wraps backward to Live Log Drawer
            cycler.Cycle(forward: false).ShouldBeTrue();
            logButton.IsFocused.ShouldBeTrue();

            // Shift+F6 skips hidden Inspector back to Main Content
            cycler.Cycle(forward: false).ShouldBeTrue();
            mainButton.IsFocused.ShouldBeTrue();
        }
        finally
        {
            window.Close();
        }
    }
}
