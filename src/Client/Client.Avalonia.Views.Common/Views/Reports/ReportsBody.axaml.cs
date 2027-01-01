using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Reports;

namespace Client.Views.Shared.Reports;

/// <summary>
/// The cards of the reports. The dialog or the page around them, with the title and the counter, is of the platform.
/// </summary>
public sealed partial class ReportsBody : UserControl
{
    public ReportsBody() => InitializeComponent();

    private void Closed_Click(object? sender, RoutedEventArgs e) => (DataContext as ReportsVM)?.ToggleClosed();
    private void Delete_Click(object? sender, RoutedEventArgs e) => Run(sender, (reports, card) => reports.DeleteMessage(card));
    private void Close_Click(object? sender, RoutedEventArgs e) => Run(sender, (reports, card) => reports.Close(card));
    private void Reopen_Click(object? sender, RoutedEventArgs e) => Run(sender, (reports, card) => reports.Reopen(card));
    private void GoToMessage_Click(object? sender, RoutedEventArgs e) => Run(sender, (reports, card) => reports.GoToMessage(card));

    private void Ban_Click(object? sender, RoutedEventArgs e) => Run(sender, (reports, card) =>
    {
        reports.Ban(card);
        return Task.CompletedTask;
    });

    private void Profile_Click(object? sender, RoutedEventArgs e) => Run(sender, (reports, card) =>
    {
        reports.ViewProfile(card);
        return Task.CompletedTask;
    });

    private void Run(object? sender, Func<ReportsVM, ReportCardVM, Task> action)
    {
        if (DataContext is ReportsVM reports && (sender as Control)?.DataContext is ReportCardVM card)
            _ = action(reports, card);
    }
}
