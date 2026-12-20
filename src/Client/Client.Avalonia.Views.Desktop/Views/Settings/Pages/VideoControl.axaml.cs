using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Settings.Pages;
using Client.Views.Common;
using Client.Views.Dialogs;
using Client.Views.Shared;
using ReactiveUI;
using ReactiveUI.Primitives;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Views.Settings.Pages;

public sealed partial class VideoControl : ViewControl<VideoControlVM>
{
    private void ConfigureCodec(object? sender, RoutedEventArgs e) => UiTask.Run(() => ConfigureCodecAsync(sender));

    private async Task ConfigureCodecAsync(object? sender)
    {
        if (DataContext is not VideoControlVM vm || sender is not Control { DataContext: CodecSelectionVM selection })
            return;
        if (await vm.OpenCodecSettingsAsync(selection) is { } settings)
            await InWindowDialog.ShowAsync(new CodecSettingsDialog { DataContext = settings }, this, false);
    }

    public VideoControl()
    {
        InitializeComponent();

        WhenActivated(disposables =>
        {
            ViewModel!.ShowMessageBox.RegisterMessageBoxHandler(this).DisposeWith(disposables);
            ViewModel.RestartApplication.RegisterHandler(context =>
            {
                DesktopHost.Current?.Restart();
                context.SetOutput(default(RxVoid));
            }).DisposeWith(disposables);
        });
    }
}
