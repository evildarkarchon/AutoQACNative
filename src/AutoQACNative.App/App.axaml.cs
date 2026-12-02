using AutoQACNative.App.Composition;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App;

public partial class App : Application
{
    private ServiceProvider? _ownedServiceProvider;

    public IServiceProvider? Services { get; private set; }

    public App()
    {
    }

    public App(IServiceProvider services)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Services is null)
        {
            _ownedServiceProvider = ServiceCompositionRoot.BuildServiceProvider();
            Services = _ownedServiceProvider;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = Services.GetRequiredService<MainWindowViewModel>()
            };
            desktop.Exit += OnDesktopExit;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        _ownedServiceProvider?.Dispose();
        _ownedServiceProvider = null;
    }
}
