using Avalonia.Controls;

namespace AutoQACNative.App.Views.Pages;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    public bool FocusPrimaryControl() => ThemeModeComboBox?.Focus() == true;
}
