using Avalonia.Controls;

namespace AutoQACNative.App.Views.Pages;

public partial class ReportView : UserControl
{
    public ReportView()
    {
        InitializeComponent();
    }

    public bool FocusSearchBox() => RecordsSearchBox?.Focus() == true;

    public bool FocusSummaryHeading() => ReportSummaryFocusHost?.Focus() == true;
}
