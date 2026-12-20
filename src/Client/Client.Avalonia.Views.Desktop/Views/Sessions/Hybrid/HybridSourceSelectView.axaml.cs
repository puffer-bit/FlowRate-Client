using System;
using System.Reactive.Disposables;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Client.Views.Dialogs;
using Client.Views.Common;
using ReactiveUI;
using ReactiveUI.Primitives;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Sessions.Hybrid;

public sealed partial class HybridSourceSelectView : ViewControl<VideoSourceSelectWindowVM>
{
    private static readonly TimeSpan SourcesRefreshInterval = TimeSpan.FromSeconds(2);

    public HybridSourceSelectView(VideoSourceSelectWindowVM viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.LoadSources();
    }

    public HybridSourceSelectView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            ViewModel!.CloseWindow.RegisterCloseHandler(this).DisposeWith(disposables);
            ViewModel!.ShowMessageBox.RegisterMessageBoxHandler(this).DisposeWith(disposables);

            // The windows and the monitors are listed again while the dialog is open
            var refresh = new DispatcherTimer { Interval = SourcesRefreshInterval };
            refresh.Tick += async (_, _) => await ViewModel!.RefreshSourcesAsync();
            refresh.Start();
            Disposable.Create(refresh.Stop).DisposeWith(disposables);
        });
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        // Run after the overlay's automatic focus so opening the dialog starts at the source.
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsLoaded)
                return;

            if (ViewModel?.IsCameraMode == true)
                CameraSourceBox.Focus();
            else if (ViewModel?.UsesSystemPicker == true)
                SystemSourceButton.Focus();
            else
                WindowsSourceButton.Focus();

            SettingsScroll.ScrollToHome();
        }, DispatcherPriority.Input);
    }

}
