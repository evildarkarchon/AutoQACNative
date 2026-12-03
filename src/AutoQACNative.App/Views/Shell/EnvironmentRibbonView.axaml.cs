using AutoQACNative.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AutoQACNative.App.Views.Shell;

public partial class EnvironmentRibbonView : UserControl
{
    public EnvironmentRibbonView()
    {
        InitializeComponent();
    }

    private void OnApplyAlternateOutputDirClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is EnvironmentRibbonViewModel vm && AlternateOutputDirTextBox is not null)
        {
            var text = AlternateOutputDirTextBox.Text;
            ViewModelTaskHelpers.FireAndForgetSafe(() => vm.SetAlternateOutputDirectoryAsync(text));
        }
    }
}
