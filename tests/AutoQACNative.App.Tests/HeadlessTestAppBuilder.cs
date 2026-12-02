using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(AutoQACNative.App.Tests.HeadlessTestAppBuilder))]

namespace AutoQACNative.App.Tests;

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
