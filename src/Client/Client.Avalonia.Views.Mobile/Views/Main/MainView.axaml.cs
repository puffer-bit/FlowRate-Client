using System;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Mobile.Views.Common;
using Client.Mobile.Views.Sessions.Chat;
using Client.Mobile.Views.Sessions.Hybrid;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Client.Application.Settings;
using Client.Avalonia.Controls.Chat;
using Client.Avalonia.Controls.Menus;
using Client.Avalonia.Localization;
using Client.Mobile.Platform;
using Client.Services;
using Client.ViewModels.Dialogs;
using Client.ViewModels.Main;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions;
using Client.ViewModels.Sessions.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.Mobile.Views.Main;

/// <summary>
/// The root view. It stands where the main window stands on the desktop, so it answers the same view
/// model: the home screen holds the server, its chats or sessions and the voice session we are in, and
/// the open session slides in over it. The connect form, the profile and the settings take the whole
/// screen, and message boxes lie over everything.
/// </summary>
public sealed partial class MainView : UserControl
{
    private readonly MainWindowVM? _viewModel;
    // Made anew for every other chat that is opened: a view that showed one chat kept rows of it in its
    // list, and they came up over the next chat. The same chat opened again keeps its view
    private ChatView _chatView;
    private bool _isChatViewUsed;
    private Func<Task<string>>? _quickReaction;
    private readonly HybridSessionView _hybridView = new();

    // The chat on screen asks for its message boxes itself; the registration follows the chat
    private readonly SerialDisposable _chatDialogs = new();
    private readonly SerialDisposable _hybridDialogs = new();

    private readonly MainViewNavigation _navigation;
    private readonly IServiceProvider? _services;
    private TopLevel? _topLevel;
    private readonly KeyboardInsetsController _keyboard;
    private readonly ScreenSlideController _screenSlide;
    private bool _isInitialized;

    /// <summary>
    /// Raised once the application has loaded under the startup screen, from when actions asked for from
    /// outside, such as answering a call from its notification, can be carried out.
    /// </summary>
    public event Action? ApplicationLoaded;

    /// <summary>Shows the shared dialogs over this view; the host makes it the presenter of the platform.</summary>
    public Client.Views.Shared.Dialogs.IDialogPresenter Dialogs => _navigation.Dialogs;

    public MainView()
    {
        InitializeComponent();
        _keyboard = new KeyboardInsetsController(this, () => Root);
        _navigation = new MainViewNavigation(this, DialogLayer, ShowCurrentScreen,
            () => _viewModel?.CurrentContent as ActiveHybridSessionVM, () => _services);

        ServerMenu.Dismissed += () => TryCloseServerMenu();
        ChatMenu.Dismissed += () => TryCloseChatMenu();
        HybridSessionMenu.Dismissed += () => TryClose(HybridSessionMenu);
        SessionMoveMenu.Dismissed += () => TryClose(SessionMoveMenu);
        ChatMuteMenu.Dismissed += () => TryClose(ChatMuteMenu);
        CategoryMenu.Dismissed += () => TryClose(CategoryMenu);
        CategoryColorMenu.Dismissed += () => TryClose(CategoryColorMenu);
        StatusMenu.Dismissed += () => TryClose(StatusMenu);
        PeerMenu.Dismissed += () => TryClose(PeerMenu);
        PokeMenu.Dismissed += () => TryClose(PokeMenu);
        AfkMenu.Dismissed += () => TryClose(AfkMenu);
        CallBar.AfkReasonRequested += OpenAfkMenu;
        PeerStatsMenu.Dismissed += () => TryClose(PeerStatsMenu);
        PeerStatsMenu.PropertyChanged += (_, e) =>
        {
            if (e.Property == PopupMenu.IsOpenProperty && !PeerStatsMenu.IsOpen)
                PeerStatsMenu.DataContext = null;
        };
        AudioDevicesMenu.Dismissed += () => TryClose(AudioDevicesMenu);
        SharedMenu.Dismissed += () => TryClose(SharedMenu);
        PopupMenus.Host = SharedMenu;
        AppMenu.Presenter = PopupMenus.Presenter;
        // Menus open where they were asked for
        PopupMenu.TrackPresses(this);

        _chatView = AddChatView();
        _screenSlide = new ScreenSlideController(Home, Screen, Root, hidden: () =>
        {
            _chatView.IsVisible = false;
            ShowHybridView(false);
        });
    }

    private ChatView AddChatView()
    {
        // Null and not left unset: the chat view would take the main view model from the tree
        var view = new ChatView { DataContext = null, IsVisible = false, QuickReaction = _quickReaction };
        view.BackRequested += OnChatBackRequested;

        // Shown over the session and the home screen
        SheetLayer.Children.Add(view.DetachMessageMenu());
        // Under the view of a voice session
        Screen.Children.Insert(0, view);
        return view;
    }

    private void ReplaceChatView()
    {
        _chatView.BackRequested -= OnChatBackRequested;
        _chatView.DataContext = null;
        Screen.Children.Remove(_chatView);
        SheetLayer.Children.Remove(_chatView.DetachMessageMenu());

        _chatView = AddChatView();
        _isChatViewUsed = false;
    }

    private void OnChatBackRequested() => _viewModel?.ShowHome();

    /// <param name="services">Where the settings take the services they change.</param>
    public MainView(MainWindowVM viewModel, IServiceProvider services) : this()
    {
        _viewModel = viewModel;
        _services = services;
        DataContext = viewModel;
        var behavior = services.GetRequiredService<IBehaviorService>();
        _quickReaction = async () => (await behavior.GetSettingsAsync()).QuickReaction;
        _chatView.QuickReaction = _quickReaction;
        Sessions.ChatMenuRequested += OpenChatMenu;
        HomeChats.ChatMenuRequested += OpenChatMenu;
        HomeChats.ChatRequested += chat => viewModel.SessionsList.SelectedSession = chat;
        Sessions.HybridMenuRequested += OpenHybridMenu;
        Sessions.CategoryMenuRequested += OpenCategoryMenu;
        Sessions.PeerMenuRequested += OpenPeerMenu;
        _hybridView.PeerMenuRequested += OpenPeerMenu;
        _hybridView.BackRequested += viewModel.ShowHome;
        _hybridView.StatsRequested += _navigation.OpenHybridStats;
        _hybridView.AudioDevicesRequested += () => AudioDevicesMenu.IsOpen = true;

        viewModel.ShowMessageBox.RegisterHandler(async context =>
            context.SetOutput(await _navigation.ShowMessageBoxAsync(context.Input)));
        viewModel.SessionsList.ShowMessageBox.RegisterHandler(async context =>
            context.SetOutput(await _navigation.ShowMessageBoxAsync(context.Input)));
        viewModel.OpenSettingsScreen = _navigation.OpenSettings;
        viewModel.ShowConnectWindow.RegisterHandler(async context =>
            context.SetOutput(await _navigation.ShowConnectAsync(context.Input)));
        viewModel.ShowCreateSessionWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowCreateSessionAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.ShowForwardWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowForwardAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.ShowShareWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowShareAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.ShowReportWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowReportAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.ShowReportsWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowReportsAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.ShowContactsWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowContactsAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.ShowUserProfileWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowProfileAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.ShowAccountSecurityWindow.RegisterHandler(async context =>
        {
            await _navigation.ShowAccountSecurityAsync(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        viewModel.AskLogin.RegisterHandler(async context =>
            context.SetOutput(await _navigation.ShowLoginPromptAsync(context.Input)));

        // The list is filled again after a lost connection, with new peers for the session on screen
        viewModel.SessionsList.Sessions.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (viewModel.CurrentContent is ActiveHybridSessionVM shown)
                _hybridView.ShowPeers(FindListSession(shown.Model.Id)?.Peers);
        });

        // A session that ends is taken off the screen from the thread its event came on
        viewModel.WatchProperty(nameof(MainWindowVM.CurrentContent), vm => vm.CurrentContent)
            .Subscribe(_ => Dispatcher.UIThread.Post(ShowCurrentScreen));

        // The hidden chat view keeps the last chat, so that opening it again costs little; it lets go
        // of a chat that is closed, and of every chat of a connection that is gone
        viewModel.WatchProperty(nameof(MainWindowVM.OpenedSessions), vm => vm.OpenedSessions)
            .Subscribe(opened => Dispatcher.UIThread.Post(() => FollowOpenedSessions(opened)));

        // The menu of the server is about the server we are connected to
        viewModel.ServerTitle.WatchProperty(nameof(ServerTitleVM.IsReady), title => title.IsReady)
            .Where(isReady => !isReady)
            .Subscribe(_ => Dispatcher.UIThread.Post(() => TryCloseServerMenu()));


        ShowCurrentScreen();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel != null)
            _topLevel.BackRequested += OnBackRequested;

        _keyboard.Attach(_topLevel);

        // The view comes back to the tree when the activity is created again; the application is loaded once
        if (!_isInitialized && _viewModel != null)
        {
            _isInitialized = true;
            // Let the root and its startup screen enter the tree before loading begins.
            Dispatcher.UIThread.Post(() => _ = InitializeAsync(_viewModel), DispatcherPriority.Background);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel != null)
            _topLevel.BackRequested -= OnBackRequested;
        _topLevel = null;
        _keyboard.Detach();

        base.OnDetachedFromVisualTree(e);
    }

    // The system changes the padding as its bars come and go, which moves the edge the keyboard's room is counted from
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (_keyboard != null && (change.Property == PaddingProperty || change.Property == BoundsProperty))
            _keyboard.MakeRoom();
    }

    private async Task InitializeAsync(MainWindowVM viewModel)
    {
        // The root is already visible; the callback also enables the shared development warning.
        await viewModel.Initialize(() => { }, StartupOverlay.FadeOutAsync);
        ApplicationLoaded?.Invoke();
    }

    private void ShowCurrentScreen()
    {
        if (_viewModel?.CurrentContent is not ActiveHybridSessionVM)
            TryClose(AudioDevicesMenu);

        var overlay = _navigation.GetOverlay();
        if (!ReferenceEquals(Overlay.Content, overlay))
        {
            Overlay.IsTransitionReversed = overlay == null;
            Overlay.Content = overlay;
        }

        if (_viewModel?.CurrentContent is ActiveChatSessionVM chat)
        {
            if (!ReferenceEquals(_chatView.DataContext, chat))
            {
                if (_isChatViewUsed)
                    ReplaceChatView();
                _isChatViewUsed = true;
                _chatView.DataContext = chat;
                _chatDialogs.Disposable = chat.ShowMessageBox.RegisterHandler(async context =>
                    context.SetOutput(await _navigation.ShowMessageBoxAsync(context.Input)));
            }
            else if (!_chatView.IsVisible)
            {
                // The same chat comes back from the home screen: it opens at its newest message, as
                // any chat does
                _chatView.ScrollToNewest();
            }

            ChatOpenTrace.Mark("chat view bound");
            _chatView.IsVisible = true;
            ShowHybridView(false);
            _screenSlide.Show();
            return;
        }

        if (_viewModel?.CurrentContent is ActiveHybridSessionVM hybrid)
        {
            _chatView.IsVisible = false;

            if (!ReferenceEquals(_hybridView.DataContext, hybrid))
            {
                _hybridView.DataContext = hybrid;
                _hybridDialogs.Disposable = hybrid.ShowMessageBox.RegisterHandler(async context =>
                    context.SetOutput(await _navigation.ShowMessageBoxAsync(context.Input)));
            }

            // Shown since it was joined, so its row is in the list already
            _hybridView.ShowPeers(FindListSession(hybrid.Model.Id)?.Peers);
            ShowHybridView(true);
            _screenSlide.Show();
            return;
        }

        // The session slides away with what it showed, and is let go once it is off the screen
        _screenSlide.Hide();
    }

    private void ReleaseChat()
    {
        _chatView.DataContext = null;
        _chatDialogs.Disposable = null;
    }

    private readonly SerialDisposable _openedSessions = new();

    private void FollowOpenedSessions(OpenedSessions? opened)
    {
        if (_chatView.DataContext != null && _viewModel?.CurrentContent != _chatView.DataContext)
            ReleaseChat();

        if (opened == null)
        {
            _openedSessions.Disposable = null;
            return;
        }

        void OnSessionClosed(IMainWindowContentVM session) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_chatView.DataContext, session) && _viewModel?.CurrentContent != session)
                ReleaseChat();
        });

        opened.SessionClosed += OnSessionClosed;
        _openedSessions.Disposable = Disposable.Create(() => opened.SessionClosed -= OnSessionClosed);
    }

    // The view of a voice session is in the tree only while it is shown, as it always was
    private void ShowHybridView(bool show)
    {
        if (show && !Screen.Children.Contains(_hybridView))
            Screen.Children.Add(_hybridView);
        else if (!show)
            Screen.Children.Remove(_hybridView);
    }



    // Back dismisses overlays first, then returns from a session to the personal chat list.
    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        if (MobilePlatform.Current?.DismissTextMenu() == true)
        {
            e.Handled = true;
            return;
        }

        if (_navigation.TryGoBack())
        {
            e.Handled = true;
            return;
        }

        if (_viewModel?.IsStartupScreenShown == true)
        {
            MobilePlatform.Current?.Exit(removeFromRecents: true);
            e.Handled = true;
            return;
        }

        // An image opened over the chat covers everything of the chat
        if (_chatView.TryCloseImageViewer())
        {
            e.Handled = true;
            return;
        }

        // A screen watched over the whole display covers the session
        if (_hybridView.TryCloseFullscreen())
        {
            e.Handled = true;
            return;
        }

        // Menus close before navigating away from the current screen.
        if (TryCloseAnyMenu())
        {
            e.Handled = true;
            return;
        }

        if (_viewModel?.CurrentContent != null)
        {
            if (!_chatView.TryCloseMenu() && !_chatView.TryCloseMessageDetails() && !_chatView.TryCloseViewers()
                && !_chatView.TryClosePinnedMessages())
            {
                _viewModel.ShowHome();
            }

            e.Handled = true;
            return;
        }

        e.Handled = true;

        // Nothing is left but the application itself, which is asked about first
        _ = AskToExitAsync();
    }

    // The question takes the place of the dialog the desktop shows on closing its window. Back once
    // more agrees, so two presses in a row leave the application as they do in most others
    private async Task AskToExitAsync()
    {
        var answer = await _navigation.ShowMessageBoxAsync(new MessageBoxVM(Icon.Question, Buttons.YesNo,
            Strings.Get("closeApp.question.back"), Strings.Get("closeApp.title")), Result.Yes);

        if (answer == Result.Yes)
            MobilePlatform.Current?.Exit(removeFromRecents: false);
    }
}
