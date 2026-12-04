using System;
using System.Threading.Tasks;
using Client.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Disposables;
using Client.Application.Coordinator;
using Client.Application.Sounds;
using Client.Core.Push;
using Client.Views.Connections;
using Client.Views.Dialogs;
using Client.Views.Profile;
using Client.Views.ServerSettings;
using Client.Views.Sessions.Create;
using Client.Views.Sessions.Chat;
using Client.Views.Sessions.Hybrid;
using Client.Views.Settings;
using Client.Views.Common;
using Client.Avalonia.Controls.Chat;
using Client.ViewModels.Main;
using Client.ViewModels.Sessions;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions.Hybrid;

namespace Client.Views.Main;

/// <summary>
/// Everything the application shows, with the dialogs its view model asks for. It knows nothing of
/// the window around it, so that it can be the whole page where there are no windows.
/// </summary>
public partial class MainView : ViewControl<MainWindowVM>
{
    /// <summary>
    /// Plays the sound of a message that came to a chat. Without it the messages come silently.
    /// </summary>
    public ISoundService? Sounds { get; set; }

    public MainView()
    {
        InitializeComponent();
        if (Design.IsDesignMode)
            return;

        this.WhenActivated(disposables =>
        {
            ViewModel!.ShowConnectWindow.RegisterHandler(async interaction =>
            {
                interaction.SetOutput(await InWindowDialog.ShowAsync<ICoordinatorSession?>(
                    new ConnectView { DataContext = interaction.Input }, this, null));
            }).DisposeWith(disposables);

            ViewModel!.ShowSettings
                .RegisterDialogHandler(this, () => new SettingsView(), fillWindow: true)
                .DisposeWith(disposables);
            ViewModel!.ShowServerSettings
                .RegisterDialogHandler(this, () => new ServerSettingsView(), fillWindow: true)
                .DisposeWith(disposables);
            ViewModel!.ShowCreateSessionWindow
                .RegisterDialogHandler(this, () => new CreateSessionView())
                .DisposeWith(disposables);
            ViewModel!.ShowEditProfileWindow
                .RegisterDialogHandler(this, () => new EditProfileView())
                .DisposeWith(disposables);
            ViewModel!.ShowUserProfileWindow
                .RegisterDialogHandler(this, () => new UserProfileView())
                .DisposeWith(disposables);
            ViewModel!.ShowAccountSecurityWindow
                .RegisterDialogHandler(this, () => new AccountSecurityView())
                .DisposeWith(disposables);
            ViewModel!.AskLogin.RegisterLoginPromptHandler(this).DisposeWith(disposables);
            ViewModel!.ShowChatSessionSettingsWindow
                .RegisterDialogHandler(this, () => new ChatSessionSettingsView())
                .DisposeWith(disposables);

            ViewModel!.ShowHybridSessionSettingsWindow
                .RegisterDialogHandler(this, () => new HybridSessionSettingsView())
                .DisposeWith(disposables);
            ViewModel!.ShowSessionPermissionsWindow
                .RegisterDialogHandler(this, () => new Client.Views.Sessions.Permissions.SessionPermissionsView())
                .DisposeWith(disposables);

            ViewModel!.ShowMessageBox.RegisterMessageBoxHandler(this).DisposeWith(disposables);
            ViewModel!.AskDatabasePassword.RegisterDatabasePasswordHandler(this).DisposeWith(disposables);

            ObservableExtensions.Subscribe(ViewModel!.WatchProperty(nameof(MainWindowVM.CurrentContent), vm => vm.CurrentContent),
                ShowContent).DisposeWith(disposables);
            var openedSessions = new System.Reactive.Disposables.SerialDisposable().DisposeWith(disposables);
            ObservableExtensions.Subscribe(ViewModel!.WatchProperty(nameof(MainWindowVM.OpenedSessions), vm => vm.OpenedSessions),
                opened => Dispatcher.UIThread.Post(() => openedSessions.Disposable = FollowOpenedSessions(opened)))
                .DisposeWith(disposables);

            // Content shown fullscreen takes the place of the side panel too
            ObservableExtensions.Subscribe(ViewModel!.WatchProperty(nameof(MainWindowVM.IsContentFullScreen), vm => vm.IsContentFullScreen),
                ApplyContentFullScreen).DisposeWith(disposables);

            // The hybrid session runs on while a chat is shown, with its controls in the side panel,
            // so its dialogs belong to the main view and not to the view of the session
            var hybridDialogs = new System.Reactive.Disposables.SerialDisposable().DisposeWith(disposables);
            ObservableExtensions.Subscribe(ViewModel!.WatchProperty(nameof(MainWindowVM.HybridSession), vm => vm.HybridSession),
                session => hybridDialogs.Disposable = session == null ? null : RegisterHybridDialogs(session))
                .DisposeWith(disposables);

            var viewModel = ViewModel!;
            viewModel.ChatMessageReceived += OnChatMessageReceived;
            System.Reactive.Disposables.Disposable.Create(() => viewModel.ChatMessageReceived -= OnChatMessageReceived)
                .DisposeWith(disposables);
        });
    }

    /// <summary>
    /// Loads the application under the startup screen. <paramref name="show"/> makes the view visible,
    /// for prompts that come before the application is loaded.
    /// </summary>
    public async Task InitializeBeforeShowAsync(Action show)
    {
        var viewModel = ViewModel!;

        // Startup interactions must work before view activation. A password or recovery prompt
        // needs a visible owner even though the saved appearance cannot yet be read.
        using var messages = viewModel.ShowMessageBox.RegisterHandler(async context =>
        {
            show();
            context.SetOutput(await MessageBoxInteraction.ShowAsync(context.Input, this));
        });
        using var restart = viewModel.RestartWithoutMedia.RegisterHandler(context =>
        {
            DesktopHost.Current?.RestartWithoutMedia();
            context.SetOutput(default(RxVoid));
        });
        using var passwords = viewModel.AskDatabasePassword.RegisterHandler(async context =>
        {
            show();
            context.SetOutput(await DatabasePasswordInteraction.ShowAsync(context.Input, this));
        });

        // The connection at start runs under the startup screen and may ask for a login: the prompt lies over the
        // screen like the message boxes, ready before the view is activated
        using var logins = viewModel.AskLogin.RegisterLoginPromptHandler(this);

        await viewModel.Initialize(show, () => StartupOverlay.FadeOutAsync(MainInterface));
    }

    // The message is of somebody else and its chat is not muted. The sound is made also for the
    // chat the user is looking at
    private void OnChatMessageReceived(PushPayload message) =>
        Sounds?.Play(message.Mention ? SoundEvent.Mention : SoundEvent.Message);

    private MultipleDisposable RegisterHybridDialogs(ActiveHybridSessionVM session) => new()
    {
        session.ShowMessageBox.RegisterMessageBoxHandler(this),
        session.SelectSources.RegisterHandler(async interaction =>
        {
            interaction.SetOutput(await InWindowDialog.ShowAsync<ScreenShareRequest?>(
                new HybridSourceSelectView(interaction.Input), this, null));
        })
    };

    // The width of the side panel before it is dragged; the same as FalseLength of SidePanelWidthConverter
    private const double SidePanelWidth = 260;

    private void OnSidePanelSplitterDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not GridSplitter { Parent: Grid grid } || ViewModel is { IsContentFullScreen: true })
            return;

        grid.ColumnDefinitions[0].Width = new GridLength(SidePanelWidth);
        e.Handled = true;
    }

    private void ApplyContentFullScreen(bool isFullScreen)
    {
        foreach (var host in new[] { MainContentControl, ChatContentControl })
        {
            Grid.SetColumn(host, isFullScreen ? 0 : 2);
            Grid.SetColumnSpan(host, isFullScreen ? 3 : 1);
        }
    }

    // Made with the first chat shown, and kept for every chat after it
    private ChatSessionControl? _chatView;

    private void ShowContent(IMainWindowContentVM? content)
    {
        // A session that ends changes the content from the thread its event came on
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowContent(ViewModel?.CurrentContent));
            return;
        }

        if (content is ActiveChatSessionVM chat)
        {
            // The chat is given before the view joins the tree, which would give it the main view model
            if (_chatView == null)
            {
                _chatView = new ChatSessionControl { DataContext = chat };
                ChatContentControl.Content = _chatView;
            }
            else if (!ReferenceEquals(_chatView.DataContext, chat))
                _chatView.DataContext = chat;
            // The same chat comes back after something else: it opens at its newest message, as any chat does
            else if (!ChatContentControl.IsVisible)
                _chatView.ScrollToNewest();

            ChatOpenTrace.Mark("chat view bound");
            MainContentControl.Content = null;
            ChatContentControl.IsVisible = true;
            return;
        }

        ChatContentControl.IsVisible = false;
        MainContentControl.Content = content;
    }

    // The hidden chat view lets go of a chat that is closed, and of every chat of a connection that is gone
    private IDisposable? FollowOpenedSessions(OpenedSessions? opened)
    {
        if (_chatView?.DataContext is { } shown && ViewModel?.CurrentContent != shown)
            _chatView.DataContext = null;

        if (opened == null)
            return null;

        void OnSessionClosed(IMainWindowContentVM session) => Dispatcher.UIThread.Post(() =>
        {
            if (_chatView != null && ReferenceEquals(_chatView.DataContext, session) && ViewModel?.CurrentContent != session)
                _chatView.DataContext = null;
        });

        opened.SessionClosed += OnSessionClosed;
        return System.Reactive.Disposables.Disposable.Create(() => opened.SessionClosed -= OnSessionClosed);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || e.Key != Key.Escape || ViewModel is not { IsContentFullScreen: true } viewModel)
            return;

        viewModel.ExitFullScreen();
        e.Handled = true;
    }
}
