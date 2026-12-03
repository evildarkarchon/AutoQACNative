using Avalonia.Controls;

namespace AutoQACNative.App.Views.Shell;

public partial class LiveLogDrawerView : UserControl
{
    public LiveLogDrawerView()
    {
        InitializeComponent();
    }

    public bool FocusSearchBox()
    {
        if (LogSearchBox is not null && LogSearchBox.IsVisible && LogSearchBox.IsEffectivelyVisible)
        {
            return LogSearchBox.Focus();
        }

        return false;
    }
}
