using System.ComponentModel;
using System.Linq;
using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Client.Avalonia.Controls.Settings;
using Client.Avalonia.Styles.Animation;
using ReactiveUI;
using ReactiveUI.Primitives;
using Client.Views.Dialogs;
using Client.Views.Common;
using Client.ViewModels.Settings;
using Client.Services;

namespace Client.Views.Settings;

internal sealed partial class SettingsView : ViewControl<SettingsWindowVM>
{
    public SettingsView()
    {
        InitializeComponent();
        Navigation.TabPointedAt += OnTabPointedAt;
        
        if (!Design.IsDesignMode)
        {
            this.WhenActivated(disposables =>
            {
                ViewModel!.ShowMessageBox.RegisterMessageBoxHandler(this).DisposeWith(disposables);
                
                ViewModel!.ShowSetting.RegisterHandler(interaction =>
                {
                    var key = interaction.Input;

                    // The view of the tab that has just been selected is created and laid out later in this
                    // turn of the dispatcher; the setting can only be scrolled to after that
                    Dispatcher.UIThread.Post(
                        () => SettingContent.CurrentView?.GetVisualDescendants().OfType<SettingsPage>().FirstOrDefault()?.ScrollTo(key),
                        DispatcherPriority.Loaded);

                    interaction.SetOutput(RxVoid.Default);
                }).DisposeWith(disposables);

                // The section a link named: after the dialog has appeared, so that the slide to it is seen
                var viewModel = ViewModel!;
                void ShowWhenLoaded()
                {
                    if (viewModel.IsLoaded)
                        DispatcherTimer.RunOnce(viewModel.ShowLinkedSection, Motion.Get(MotionDuration.Medium));
                }

                void OnLoadedChanged(object? sender, PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(SettingsWindowVM.IsLoaded))
                        ShowWhenLoaded();
                }

                viewModel.PropertyChanged += OnLoadedChanged;
                Disposable.Create(() => viewModel.PropertyChanged -= OnLoadedChanged).DisposeWith(disposables);
                ShowWhenLoaded();

                ViewModel!.CloseWindow.RegisterCloseHandler(this).DisposeWith(disposables);
            });
        }
    }

    // Building a page and laying it out takes a moment the first time. It is done while the pointer is
    // over the line of its tab, the moment before the click, so that the click finds it ready. Done for
    // every tab as soon as the window opens, it would hold up whatever the user does meanwhile
    private void OnTabPointedAt(ISettingVM setting)
    {
        if (ViewModel is not { IsLoaded: true } viewModel || !viewModel.WhenLoaded(setting).IsCompleted)
            return;

        // After the line has drawn its hover state
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this) != null)
                SettingContent.Prepare(setting);
        }, DispatcherPriority.Background);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        ExperimentalFeatures.Changed += OnExperimentalChanged;
        ShowExperimentalFrame();
    }

    private void OnExperimentalChanged() => Dispatcher.UIThread.Post(ShowExperimentalFrame);

    // While the experimental features are on, the dialog of the settings is framed in orange; the overlay
    // fades the frame in and out
    private void ShowExperimentalFrame()
    {
        if (this.FindAncestorOfType<DialogOverlay>() is { } overlay)
            overlay.IsExperimental = ExperimentalFeatures.IsEnabled;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        ExperimentalFeatures.Changed -= OnExperimentalChanged;
        
        // The dialog is gone, however it was closed: stop the microphone test and device watching
        ViewModel?.Dispose();
    }
}