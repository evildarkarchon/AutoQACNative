using Avalonia.Controls;

namespace AutoQACNative.App.Views.Pages;

public partial class SkipListView : UserControl
{
    public SkipListView()
    {
        InitializeComponent();
    }

    public bool FocusSearchBox() => SkipListSearchBox?.Focus() == true;

    public bool FocusPrimaryControl() => SkipListSearchBox?.Focus() == true;
}
