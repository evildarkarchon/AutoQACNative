using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Runtime;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AutoQACNative.App.ViewModels;

/// <summary>
/// Root ViewModel scaffold for the Avalonia 12 desktop shell.
/// Consumes only Mutagen-free Core contracts.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    public string ApplicationTitle => "AutoQACNative";

    public IReadOnlyList<ITargetGameDescriptor> SupportedGames { get; }

    [ObservableProperty]
    private ITargetGameDescriptor? _selectedGame;

    public MainWindowViewModel(
        IGameRegistry gameRegistry,
        ISettingsService settingsService,
        LaunchOptions launchOptions)
    {
        ArgumentNullException.ThrowIfNull(gameRegistry);
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(launchOptions);

        SupportedGames = gameRegistry.Descriptors;

        var preferredGame = launchOptions.InitialGameOverride ?? settingsService.Current.LastSelectedGame;
        _selectedGame = gameRegistry.TryGetDescriptor(preferredGame, out var descriptor)
            ? descriptor
            : (SupportedGames.Count > 0 ? SupportedGames[0] : null);
    }
}
