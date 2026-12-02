using System.Runtime.InteropServices;
using AutoQACNative.App.Logging;
using AutoQACNative.App.Startup;
using Avalonia;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        using var session = AppStartupBootstrap.InitializeAsync(
            args,
            attachGlobalStaticLogger: true).GetAwaiter().GetResult();

        if (!session.IsSuccess)
        {
            ReportStartupFailure(session.Failure!);
            return 1;
        }

        var services = session.Services!;
        try
        {
            BuildAvaloniaApp(services).StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception ex)
        {
            services.GetService<DiagnosticLoggingHost>()
                ?.HandleUnhandledException(ex, "Avalonia.UIThread", isTerminating: true);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static AppBuilder BuildAvaloniaApp(IServiceProvider services)
        => AppBuilder.Configure(() => new App(services))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static void ReportStartupFailure(AppStartupFailure failure)
    {
        Console.Error.WriteLine($"{failure.Title}{Environment.NewLine}{failure.Message}");

        if (OperatingSystem.IsWindows() && Environment.UserInteractive)
        {
            const uint mbOk = 0x00000000;
            const uint mbIconError = 0x00000010;
            const uint mbIconWarning = 0x00000030;
            var icon = failure.Kind == AppStartupFailureKind.AlreadyRunning ? mbIconWarning : mbIconError;
            _ = MessageBoxW(nint.Zero, failure.Message, failure.Title, mbOk | icon);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint hWnd, string lpText, string lpCaption, uint uType);
}
