using AutoQACNative.App.Accessibility;
using AutoQACNative.App.Composition;
using AutoQACNative.App.Input;
using AutoQACNative.App.Services;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.Views;
using AutoQACNative.App.Windowing;
using AutoQACNative.Core.Abstractions;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;

namespace AutoQACNative.App;

public partial class App : Application
{
    private ServiceProvider? _ownedServiceProvider;
    private IThemeService? _themeService;
    private IReducedMotionService? _reducedMotionService;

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

        var settingsService = Services.GetRequiredService<ISettingsService>();
        _themeService = Services.GetRequiredService<IThemeService>();
        _reducedMotionService = Services.GetRequiredService<IReducedMotionService>();

        _themeService.Initialize(this, settingsService.Current.Ui);
        _reducedMotionService.SetHighContrastOverride(_themeService.IsHighContrastActive);
        _themeService.ThemeChanged += OnThemeServiceChanged;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = Services.GetRequiredService<MainWindowViewModel>();
            var mainWindow = new MainWindow(
                viewModel,
                _themeService,
                Services.GetRequiredService<IWindowBoundsManager>(),
                Services.GetRequiredService<IActiveRunCloseGuard>(),
                Services.GetRequiredService<IKeyboardShortcutRouter>(),
                Services.GetRequiredService<ILandmarkFocusCycler>(),
                Services.GetRequiredService<IUiaAnnouncementService>(),
                settingsService);

            desktop.MainWindow = mainWindow;
            desktop.Exit += OnDesktopExit;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnThemeServiceChanged(object? sender, ThemeStateSnapshot state)
    {
        _reducedMotionService?.SetHighContrastOverride(state.IsHighContrastActive);
    }

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeServiceChanged;
        }

        _ownedServiceProvider?.Dispose();
        _ownedServiceProvider = null;
    }
}
