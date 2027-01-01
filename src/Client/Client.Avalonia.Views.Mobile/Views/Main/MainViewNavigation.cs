using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Mobile.Views.Sessions.Chat;
using Client.ViewModels.Settings;
using Client.ViewModels.Reports;
using Client.ViewModels.Sessions.Forward;
using Client.Mobile.Views.Reports;
using Client.Mobile.Views.Connections;
using Client.Mobile.Views.Dialogs;
using Client.Mobile.Views.Notifications;
using Client.Mobile.Views.Profile;
using Client.Mobile.Views.Sessions.Create;
using Client.Mobile.Views.Sessions.Hybrid;
using Client.Mobile.Views.Settings;
using Client.Avalonia.Controls.Avatars;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Services;
using Client.ViewModels.Connections;
using Client.ViewModels.Dialogs;
using Client.Views.Shared.Dialogs;
using Client.ViewModels.Notifications;
using Client.Mobile.Views.People;
using Client.ViewModels.People;
using Client.ViewModels.Profile;
using Client.ViewModels.Sessions.Create;
using Client.ViewModels.Sessions.Hybrid;

using RxVoid = ReactiveUI.Primitives.RxVoid;
using Client.Views.Shared.Chat;

namespace Client.Mobile.Views.Main;

/// <summary>Owns overlay screens, modal dialogs and their back navigation.</summary>
internal sealed class MainViewNavigation
{
    private ConnectView? _connectView;
    private ProfileView? _profileView;
    private Action? _cancelAvatarEdit;
    private AccountSecurityView? _securityView;
    private readonly List<LoginPromptVM> _loginPrompts = [];
    private SettingsView? _settingsView;
    private NotificationsPage? _notificationsPage;
    private HybridSessionStatsPage? _hybridStatsPage;
    private CreateSessionView? _createSessionView;
    private ContactsPage? _contactsPage;
    private ForwardMessagePage? _forwardPage;
    private ReportPage? _reportPage;
    private ReportsPage? _reportsPage;
    private ShareContentPage? _sharePage;

    private readonly Control _owner;
    private readonly Panel _dialogLayer;

    /// <summary>Shows the shared dialogs on the dialog layer; the host makes it the presenter of the platform.</summary>
    public ScreenDialogPresenter Dialogs { get; }
    private readonly Action _showCurrentScreen;
    private readonly Func<ActiveHybridSessionVM?> _currentHybrid;
    private readonly Func<IServiceProvider?> _getServices;
    private IServiceProvider? Services => _getServices();

    public MainViewNavigation(Control owner, Panel dialogLayer, Action showCurrentScreen,
        Func<ActiveHybridSessionVM?> currentHybrid, Func<IServiceProvider?> getServices)
    {
        _owner = owner;
        _dialogLayer = dialogLayer;
        Dialogs = new ScreenDialogPresenter(dialogLayer);
        _showCurrentScreen = showCurrentScreen;
        _currentHybrid = currentHybrid;
        _getServices = getServices;
    }

    public Control? GetOverlay()
    {
        // Statistics belong to the session that opened them.
        if (_hybridStatsPage != null && (_currentHybrid() is not ActiveHybridSessionVM currentHybrid
            || !ReferenceEquals(_hybridStatsPage.DataContext, currentHybrid.StatusBar)))
        {
            _hybridStatsPage.DataContext = null;
            _hybridStatsPage = null;
        }

        var overlay = (Control?)_connectView ?? (Control?)_sharePage ?? (Control?)_securityView ?? (Control?)_reportPage ?? (Control?)_profileView
                      ?? (Control?)_forwardPage ?? (Control?)_createSessionView ?? (Control?)_contactsPage ?? (Control?)_reportsPage ?? (Control?)_settingsView ?? (Control?)_notificationsPage
                      ?? _hybridStatsPage;
        return overlay;
    }

    public bool TryGoBack()
    {
        if (_cancelAvatarEdit != null)
        {
            _cancelAvatarEdit();
            return true;
        }

        // The shared dialogs, message boxes among them
        if (Dialogs.TryDismissTopmost())
            return true;

        if (_loginPrompts.Count > 0)
        {
            _loginPrompts[^1].CancelCommand.Execute().Subscribe();
            return true;
        }

        if (_connectView?.DataContext is ConnectWindowVM connect)
        {
            // While it connects the form stays: it closes itself or tells why it could not connect
            if (!connect.IsBusy)
                connect.CloseCommand.Execute().Subscribe();

            return true;
        }

        if (_sharePage?.DataContext is ShareContentVM share)
        {
            share.CloseCommand.Execute().Subscribe();
            return true;
        }

        if (_securityView?.DataContext is AccountSecurityVM security)
        {
            // Back leaves a change first, then the screen; a change being made is waited for
            if (!security.IsBusy)
                (security.IsChanging ? security.BackCommand : security.CloseCommand).Execute().Subscribe();

            return true;
        }

        if (_reportPage?.DataContext is ReportVM report)
        {
            // A report on its way is waited for
            if (!report.IsBusy)
                report.CloseCommand.Execute().Subscribe();

            return true;
        }

        if (_profileView?.DataContext is UserProfileWindowVM profile)
        {
            // Back leaves the editing first, then the profile; a name being saved is waited for
            if (!profile.IsBusy)
                (profile.IsEditing ? profile.CancelEditCommand : profile.CloseCommand).Execute().Subscribe();

            return true;
        }

        if (_forwardPage?.DataContext is ForwardMessageVM forwarding)
        {
            // A message on its way to the chats is waited for
            if (!forwarding.IsBusy)
                forwarding.CloseCommand.Execute().Subscribe();

            return true;
        }

        if (_createSessionView != null)
        {
            _createSessionView.GoBack();
            return true;
        }

        if (_contactsPage?.DataContext is ContactsVM contacts)
        {
            contacts.CloseCommand.Execute().Subscribe();
            return true;
        }

        if (_reportsPage?.DataContext is ReportsVM reports)
        {
            reports.CloseCommand.Execute().Subscribe();
            return true;
        }

        if (_settingsView != null)
        {
            if (!_settingsView.TryGoBack())
                CloseSettings();

            return true;
        }

        if (_notificationsPage != null)
        {
            CloseNotifications();
            return true;
        }

        if (_hybridStatsPage != null)
        {
            CloseHybridStats();
            return true;
        }

        return false;
    }

    public void OpenHybridStats()
    {
        if (_hybridStatsPage != null || _currentHybrid() is not ActiveHybridSessionVM hybrid)
            return;

        _hybridStatsPage = new HybridSessionStatsPage { DataContext = hybrid.StatusBar };
        _hybridStatsPage.CloseRequested += CloseHybridStats;
        _showCurrentScreen();
    }

    private void CloseHybridStats()
    {
        if (_hybridStatsPage == null)
            return;

        _hybridStatsPage.DataContext = null;
        _hybridStatsPage = null;
        _showCurrentScreen();
    }

    public void OpenNotifications(NotificationCenterVM notifications)
    {
        if (_notificationsPage != null)
            return;

        _notificationsPage = new NotificationsPage { DataContext = notifications };
        _notificationsPage.CloseRequested += CloseNotifications;
        _showCurrentScreen();
    }

    private void CloseNotifications()
    {
        if (_notificationsPage == null)
            return;

        _notificationsPage = null;
        _showCurrentScreen();
    }

    // The settings are built anew each time, so they open on what is saved
    public void OpenSettings()
    {
        var services = Services;
        if (_settingsView != null || services == null)
            return;

        _settingsView = new SettingsView(services, ShowMessageBoxAsync);
        _settingsView.CloseRequested += CloseSettings;
        _showCurrentScreen();
    }

    /// <summary>Opens the settings on the page of a tab, as a link asks; on their list when they have no such page.</summary>
    public void OpenSettings(SettingTabType tab)
    {
        OpenSettings();
        _settingsView?.ShowTab(tab);
    }

    private void CloseSettings()
    {
        _settingsView?.Release();
        _settingsView = null;
        _showCurrentScreen();
    }

    /// <summary>
    /// Shows the connect form until it is closed: with the session it connected, or with nothing.
    /// </summary>
    public async Task<ICoordinatorSession?> ShowConnectAsync(ConnectWindowVM connect)
    {
        // The form is taken off the screen after the view model is done with closing it
        var closed = new TaskCompletionSource<ICoordinatorSession?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = connect.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult(context.Input);
            context.SetOutput(RxVoid.Default);
        });
        using var messageBoxes = connect.ShowMessageBox.RegisterHandler(async context =>
            context.SetOutput(await ShowMessageBoxAsync(context.Input)));
        using var loginPrompts = connect.AskLogin.RegisterHandler(async context =>
            context.SetOutput(await ShowLoginPromptAsync(context.Input)));

        _connectView = new ConnectView { DataContext = connect };
        _showCurrentScreen();

        try
        {
            return await closed.Task;
        }
        finally
        {
            _connectView = null;
            _showCurrentScreen();

            // The form is gone, however it was closed: stop connecting in the background
            connect.CancelTasks();
        }
    }

    /// <summary>
    /// Shows the profile of a user over the screen it was asked from, until it is closed.
    /// </summary>
    public async Task ShowProfileAsync(UserProfileWindowVM profile)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var view = new ProfileView { DataContext = profile };

        using var close = profile.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });
        using var focus = profile.FocusName.RegisterHandler(context =>
        {
            view.FocusNameInput();
            context.SetOutput(RxVoid.Default);
        });
        using var avatarPicker = RegisterAvatarPicker(profile.AvatarPicker, view);

        _profileView = view;
        _showCurrentScreen();

        try
        {
            await closed.Task;
        }
        finally
        {
            _cancelAvatarEdit?.Invoke();
            _profileView = null;
            _showCurrentScreen();
        }
    }

    /// <summary>
    /// Answers the file and crop requests of an avatar picker over <paramref name="view"/>; the crop opens on the
    /// dialog layer and is cancelled by Back.
    /// </summary>
    private IDisposable RegisterAvatarPicker(AvatarPickerVM picker, Control view) => new CompositeDisposable(
        picker.PickAvatarFile.RegisterHandler(async context =>
        {
            var storage = TopLevel.GetTopLevel(_owner)?.StorageProvider;
            var files = storage == null
                ? []
                : await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = Strings.Get("profile.avatar.pickerTitle"),
                    AllowMultiple = false,
                    FileTypeFilter = [PickedFiles.ImageFileType(Strings.Get("profile.avatar.fileType"))]
                });

            context.SetOutput((await PickedFiles.FromAsync(files)).FirstOrDefault());
        }),
        picker.EditAvatar.RegisterHandler(async context =>
        {
            var session = context.Input;
            var editor = new AvatarEditor();
            editor.SetPicture(session.Picture);
            var answer = new TaskCompletionSource<PreparedAvatar?>(TaskCreationOptions.RunContinuationsAsynchronously);
            editor.TransformRequested += mirror =>
            {
                session.Transform(mirror);
                editor.SetPicture(session.Picture);
            };
            editor.ResetRequested += () =>
            {
                session.Reset();
                editor.SetPicture(session.Picture);
            };
            editor.Accepted += () => answer.TrySetResult(session.Prepare(editor.Crop));
            editor.Cancelled += () => answer.TrySetResult(null);
            var card = new Border
            {
                Margin = new Thickness(16),
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
                Child = editor
            };
            card.Bind(Border.BackgroundProperty, card.GetResourceObservable("BackgroundBrush"));
            card.Bind(Border.CornerRadiusProperty, card.GetResourceObservable("SurfaceCornerRadius"));
            var backdrop = new Border { Child = card };
            backdrop.Bind(Border.BackgroundProperty, backdrop.GetResourceObservable("DialogBackdropBrush"));
            _cancelAvatarEdit = () => answer.TrySetResult(null);
            _dialogLayer.Children.Add(backdrop);
            try
            {
                context.SetOutput(await answer.Task);
            }
            finally
            {
                _dialogLayer.Children.Remove(backdrop);
                _cancelAvatarEdit = null;
            }
        }));

    /// <summary>Shows the contacts until they are closed: by the user, or by writing to somebody.</summary>
    public async Task ShowContactsAsync(ContactsVM contacts)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = contacts.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });

        _contactsPage = new ContactsPage { DataContext = contacts };
        _showCurrentScreen();

        try
        {
            await closed.Task;
        }
        finally
        {
            _contactsPage = null;
            _showCurrentScreen();
        }
    }

    /// <summary>Shows the form that reports a message or a user until it is sent or closed.</summary>
    public async Task ShowReportAsync(ReportVM report)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = report.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });

        _reportPage = new ReportPage { DataContext = report };
        _showCurrentScreen();

        try
        {
            await closed.Task;
        }
        finally
        {
            _reportPage = null;
            _showCurrentScreen();
        }
    }

    /// <summary>Shows the reports of users until they are closed.</summary>
    public async Task ShowReportsAsync(ReportsVM reports)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = reports.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });

        _reportsPage = new ReportsPage { DataContext = reports };
        _showCurrentScreen();

        try
        {
            await closed.Task;
        }
        finally
        {
            _reportsPage = null;
            _showCurrentScreen();
        }
    }

    /// <summary>Asks which chats get what another application shared, over whatever is on the screen.</summary>
    public async Task ShowShareAsync(ShareContentVM share)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = share.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });

        _sharePage = new ShareContentPage { DataContext = share };
        _showCurrentScreen();

        try
        {
            await closed.Task;
        }
        finally
        {
            _sharePage = null;
            // The only chat it went to opens under these screens and would stay out of sight
            if (share.Sent.Count == 1)
            {
                CloseSettings();
                CloseNotifications();
                CloseHybridStats();
            }

            _showCurrentScreen();
        }
    }

    /// <summary>Shows where to forward a message until it is sent or the user changes their mind.</summary>
    public async Task ShowForwardAsync(ForwardMessageVM forwarding)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = forwarding.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });

        _forwardPage = new ForwardMessagePage { DataContext = forwarding };
        _showCurrentScreen();

        try
        {
            await closed.Task;
        }
        finally
        {
            _forwardPage = null;
            _showCurrentScreen();
        }
    }

    /// <summary>
    /// Shows the form of a new session until it is closed: by the user, or by itself once the session is created.
    /// </summary>
    public async Task ShowCreateSessionAsync(CreateSessionWindowVM createSession)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = createSession.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });

        _createSessionView = new CreateSessionView { DataContext = createSession };
        using var avatarPicker = createSession.AvatarPicker is { } picker
            ? RegisterAvatarPicker(picker, _createSessionView)
            : null;
        _showCurrentScreen();

        try
        {
            await createSession.LoadAsync();
            await closed.Task;
        }
        finally
        {
            _cancelAvatarEdit?.Invoke();
            _createSessionView = null;
            _showCurrentScreen();
        }
    }

    /// <summary>
    /// Shows what the user logs in with, opened from the menu of the server, until it is closed.
    /// </summary>
    public async Task ShowAccountSecurityAsync(AccountSecurityVM security)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var close = security.CloseWindow.RegisterHandler(context =>
        {
            closed.TrySetResult();
            context.SetOutput(RxVoid.Default);
        });

        _securityView = new AccountSecurityView { DataContext = security };
        _showCurrentScreen();

        try
        {
            await closed.Task;
        }
        finally
        {
            _securityView = null;
            _showCurrentScreen();
        }
    }

    /// <summary>Asks for what finishes a login over everything else, like a message box.</summary>
    public async Task<LoginAnswer?> ShowLoginPromptAsync(LoginPromptVM prompt)
    {
        var view = new LoginPromptView { DataContext = prompt };
        var answer = new TaskCompletionSource<LoginAnswer?>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var answers = prompt.Answers.Subscribe(given => answer.TrySetResult(given));

        _loginPrompts.Add(prompt);
        _dialogLayer.Children.Add(view);

        try
        {
            return await answer.Task;
        }
        finally
        {
            _dialogLayer.Children.Remove(view);
            _loginPrompts.Remove(prompt);
        }
    }

    public Task<Result> ShowMessageBoxAsync(MessageBoxVM messageBox) => ShowMessageBoxAsync(messageBox, Result.Cancel);

    /// <param name="backAnswer">What the system back button answers while the box is the topmost one.</param>
    public Task<Result> ShowMessageBoxAsync(MessageBoxVM messageBox, Result backAnswer) =>
        MessageBoxDialog.ShowAsync(messageBox, _owner, backAnswer);

}
