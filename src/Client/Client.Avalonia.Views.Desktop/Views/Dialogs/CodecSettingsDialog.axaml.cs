using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Settings.Pages;
using Client.Views.Shared;

namespace Client.Views.Dialogs;

internal sealed partial class CodecSettingsDialog : UserControl
{
    public CodecSettingsDialog() => InitializeComponent();

    private void Reset(object? sender, RoutedEventArgs e) => (DataContext as CodecSettingsVM)?.Reset();
    private void Cancel(object? sender, RoutedEventArgs e) => InWindowDialog.Close(this, false);
    private void Save(object? sender, RoutedEventArgs e) => UiTask.Run(SaveAsync);

    private async Task SaveAsync()
    {
        if (DataContext is CodecSettingsVM vm && await vm.SaveAsync())
            InWindowDialog.Close(this, true);
    }
}
