using System.Collections;
using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using FluentAvalonia.UI.Windowing;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(AutoQACNative.App.Tests.HeadlessTestAppBuilder))]

namespace AutoQACNative.App.Tests;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

[CollectionDefinition("HeadlessMainWindow", DisableParallelization = true)]
public sealed class HeadlessMainWindowCollection;

/// <summary>
/// FluentAvaloniaUI 3.1.0's internal Win32WindowManager registers every FAAppWindow in a static
/// dictionary keyed by HWND and only removes the entry on Win32 WM_NCDESTROY. Under Avalonia.Headless
/// on Windows, every window has HWND(0) and WM_NCDESTROY never fires, causing the second FAAppWindow
/// constructed in the test process to throw ArgumentException. Clearing the stale zero-HWND entry
/// after window.Close() keeps production FAAppWindow code unmodified while enabling full headless tests.
/// </summary>
internal static class HeadlessAppWindowCleanup
{
    private static readonly Type? HwndType = typeof(FAAppWindow).Assembly
        .GetType("FluentAvalonia.Interop.Win32.HWND");

    private static readonly FieldInfo? AppWindowRegistryField = typeof(FAAppWindow).Assembly
        .GetType("FluentAvalonia.UI.Windowing.Win32WindowManager")
        ?.GetField("_appWindowRegistry", BindingFlags.Static | BindingFlags.NonPublic);

    public static void ClearStaleHeadlessHwnd()
    {
        if (HwndType is null || AppWindowRegistryField?.GetValue(null) is not IDictionary registry)
        {
            return;
        }

        var zeroHwnd = Activator.CreateInstance(HwndType);
        if (zeroHwnd is not null && registry.Contains(zeroHwnd))
        {
            registry.Remove(zeroHwnd);
        }
    }
}
