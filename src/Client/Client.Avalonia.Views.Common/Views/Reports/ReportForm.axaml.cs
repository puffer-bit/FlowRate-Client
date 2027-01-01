using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Reports;

namespace Client.Views.Shared.Reports;

/// <summary>
/// The reasons and the details of a report. The dialog or the page around it, with the title and the buttons, is of the
/// platform.
/// </summary>
public sealed partial class ReportForm : UserControl
{
    public ReportForm() => InitializeComponent();

    private void Reason_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ReportVM report && (sender as Control)?.DataContext is ReportReasonVM reason)
            report.Pick(reason);
    }
}
