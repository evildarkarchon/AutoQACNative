using Avalonia.Controls;

namespace AutoQACNative.App.Views.Pages;

public partial class CleanView : UserControl
{
    public CleanView()
    {
        InitializeComponent();
    }

    public Control? InspectorContainer => PluginInspectorPane;

    public bool FocusSearchBox() => QueueSearchBox?.Focus() == true;

    public bool FocusPrimaryControl() => QueueSearchBox?.Focus() == true;
}
