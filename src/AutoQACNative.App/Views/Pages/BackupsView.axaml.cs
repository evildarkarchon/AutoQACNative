using Avalonia.Controls;

namespace AutoQACNative.App.Views.Pages;

public partial class BackupsView : UserControl
{
    public BackupsView()
    {
        InitializeComponent();
    }

    public bool FocusPrimaryControl() => BackupsRefreshButton?.Focus() == true;
}
