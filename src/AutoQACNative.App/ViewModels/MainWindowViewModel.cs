using AutoQACNative.Core.Abstractions;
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

    public MainWindowViewModel(IGameRegistry gameRegistry)
    {
        ArgumentNullException.ThrowIfNull(gameRegistry);

        SupportedGames = gameRegistry.Descriptors;
        _selectedGame = SupportedGames.Count > 0 ? SupportedGames[0] : null;
    }
}
