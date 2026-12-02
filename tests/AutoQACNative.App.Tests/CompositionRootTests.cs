using AutoQACNative.App.Composition;
using AutoQACNative.App.ViewModels;
using AutoQACNative.App.Views;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;
using Avalonia.Headless.XUnit;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace AutoQACNative.App.Tests;

public sealed class CompositionRootTests
{
    [Fact]
    public void BuildServiceProvider_ResolvesGameRegistryWithSkyrimAndFallout4()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider();

        var registry = provider.GetRequiredService<IGameRegistry>();
        var engine = provider.GetRequiredService<ICleaningEngine>();
        var shellService = provider.GetRequiredService<IPlatformShellService>();
        var mainViewModel = provider.GetRequiredService<MainWindowViewModel>();

        registry.SupportedGames.ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4], ignoreOrder: true);
        registry.GetDescriptor(TargetGame.SkyrimSE).GameMasterPlugin.FileName.ShouldBe("Skyrim.esm");
        registry.GetDescriptor(TargetGame.Fallout4).GameMasterPlugin.FileName.ShouldBe("Fallout4.esm");

        engine.ShouldNotBeNull();
        shellService.ShouldNotBeNull();
        mainViewModel.SupportedGames.Select(static d => d.Game)
            .ShouldBe([TargetGame.SkyrimSE, TargetGame.Fallout4], ignoreOrder: true);
        mainViewModel.SelectedGame.ShouldNotBeNull();
    }

    [AvaloniaFact]
    public void MainWindow_OpensInHeadlessAvaloniaWithCompiledBindings()
    {
        using var provider = ServiceCompositionRoot.BuildServiceProvider();
        var viewModel = provider.GetRequiredService<MainWindowViewModel>();

        var window = new MainWindow
        {
            DataContext = viewModel
        };

        window.Show();
        try
        {
            window.Title.ShouldBe("AutoQACNative");
        }
        finally
        {
            window.Close();
        }
    }
}
