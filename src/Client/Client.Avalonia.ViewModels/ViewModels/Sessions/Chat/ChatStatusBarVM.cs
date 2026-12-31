using System;
using System.Collections.Generic;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Services;
using Avalonia.Threading;
using Client.Avalonia.Localization;
using ReactiveUI;
using Client.Core.Sessions;
using Client.Core.Users;
using Shared.Enums;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Chat;

public sealed class ChatStatusBarVM : ReactiveObject, IDisposable
{
    private UserModel? _peer;
    private readonly ReactiveCommand<int, RxVoid>? _viewProfile;
    private Client.Application.Coordinator.ICoordinatorSession? _callCoordinator;
    public ReactiveCommand<RxVoid, RxVoid>? CallCommand { get; private set; }

    /// <summary>A call can be started here, or joined because one is running without us.</summary>
    public bool CanCall
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The chat has a running call this device is not in; the button joins it.</summary>
    public bool IsCallRunning
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CallTip));
        }
    }

    /// <summary>This device is in the chat's call; the button brings the call session up.</summary>
    public bool IsInCall
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CallTip));
        }
    }

    /// <summary>Shows the session of the chat's call this device is in; set by whoever shows sessions.</summary>
    public Action? ShowCallSession { get; set; }

    public string CallTip => Strings.Get(IsInCall ? "calls.open" : IsCallRunning ? "calls.join" : "calls.start");

    public bool CanHaveCalls => _session.Kind is ChatKind.Direct or ChatKind.Group;

    public void AttachCalling(Client.Application.Coordinator.ICoordinatorSession coordinator)
    {
        _callCoordinator = coordinator;
        UpdateCallAccess();
        CallCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            // Starting while a call runs joins it on the server too; its ID makes the request plain
            var running = coordinator.ChatCalls.GetValueOrDefault(_session.Id);
            if (running is { IsSelectedDevice: true })
            {
                ShowCallSession?.Invoke();
                return;
            }
            await coordinator.ChangeChatCall(_session.Id, running?.CallId ?? Guid.NewGuid(),
                running != null ? Shared.Models.DataTransferObjects.ChatCallAction.Join
                    : Shared.Models.DataTransferObjects.ChatCallAction.Start);
        }, this.WatchProperty(nameof(CanCall), vm => vm.CanCall));
        coordinator.ChatCallChanged += OnChatCallChanged;
        coordinator.StateChanged += OnCallConnectionChanged;
    }

    private void OnChatCallChanged(Shared.Models.DataTransferObjects.ChatCallDTO call)
    {
        if (call.ChatId == _session.Id)
            Dispatcher.UIThread.Post(UpdateCallAccess);
    }

    private void OnCallConnectionChanged(Client.Core.Coordinator.CoordinatorState state) =>
        Dispatcher.UIThread.Post(UpdateCallAccess);

    private void UpdateCallAccess()
    {
        var isConnected = _callCoordinator?.ConnectionStatus == Client.Core.Coordinator.CoordinatorState.Connected;
        var running = isConnected && CanHaveCalls ? _callCoordinator!.ChatCalls.GetValueOrDefault(_session.Id) : null;
        IsCallRunning = running != null;
        IsInCall = running is { IsSelectedDevice: true };
        CanCall = CanHaveCalls && Client.Core.Media.MediaRuntime.IsVoiceEnabled && isConnected && !IsPeerDeleted && !IsPeerBlocked;
    }

    public bool IsDirect => _session.Kind == ChatKind.Direct;
    /// <summary>The chat is shown with an avatar: the other member's in a direct chat, its own in a group.</summary>
    public bool HasAvatar => _session.IsPrivate;
    public bool HasViewers => Viewers != null;
    public string Name => !IsDirect ? _session.Name
        : IsPeerDeleted ? Strings.Get("chat.deletedUser") : _peer?.DisplayName ?? _peer?.Username ?? string.Empty;

    /// <summary>The other member of a direct chat was deleted: nobody is left to write or call.</summary>
    public bool IsPeerDeleted
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The other member of a direct chat is blocked by the current user: the server takes no calls to them.</summary>
    public bool IsPeerBlocked
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateCallAccess();
        }
    }

    /// <summary>The other member of a direct chat was deleted: shown as a ghost, without a status.</summary>
    public void ApplyDeletedPeer()
    {
        _peer = null;
        IsPeerDeleted = true;
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(AvatarUrl));
        this.RaisePropertyChanged(nameof(PeerStatus));
        this.RaisePropertyChanged(nameof(PeerIsMobile));
        this.RaisePropertyChanged(nameof(PeerKind));
        UpdateCallAccess();
    }
    public string? AvatarUrl => IsDirect ? _peer?.AvatarUrl : _session.AvatarUrl;
    public Shared.Enums.User.UserStatus? PeerStatus => _peer?.Status;
    public bool PeerIsMobile => _peer?.IsMobile == true;
    /// <summary>Whether the other member of a direct chat is a person or a bot; a person for groups.</summary>
    public Shared.Enums.User.UserKind PeerKind => IsDirect ? _peer?.Kind ?? default : default;

    public void ApplyPeer(UserModel peer)
    {
        _peer = peer;
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(AvatarUrl));
        this.RaisePropertyChanged(nameof(PeerStatus));
        this.RaisePropertyChanged(nameof(PeerIsMobile));
        this.RaisePropertyChanged(nameof(PeerKind));
    }
    public ChatViewersVM? Viewers
    {
        get;
        init
        {
            field = value;
            if (field != null) field.PropertyChanged += OnViewersChanged;
        }
    }
    public bool IsPinsOpen
    {
        get;
        set
        {
            // Keep the shared panel open while switching its content.
            this.RaiseAndSetIfChanged(ref field, value);
            if (value) Viewers?.Close();
            this.RaisePropertyChanged(nameof(IsSidePanelOpen));
        }
    }
    public bool IsSidePanelOpen => IsPinsOpen || Viewers?.IsOpen == true;

    private void OnViewersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(ChatViewersVM.IsOpen)) return;
        if (Viewers?.IsOpen == true) IsPinsOpen = false;
        this.RaisePropertyChanged(nameof(IsSidePanelOpen));
    }
    public Interaction<ChatInfoWindowVM, RxVoid> ShowInfo { get; } = new();
    public ReactiveCommand<RxVoid, RxVoid> OpenInfoCommand { get; }

    /// <summary>
    /// Messages are being fetched, either the first page or an older one.
    /// </summary>
    public bool IsLoading
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>The connection is down: what is sent waits in the chat until it is back.</summary>
    public bool IsWaitingForNetwork
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>
    /// The line under the chat name: what is going on right now, otherwise what the chat is about.
    /// </summary>
    public string StatusText => IsWaitingForNetwork ? Strings.Get("chat.outgoing.waitingForNetwork")
        : _typingNames.Count > 0
        ? Strings.Format(_typingNames.Count == 1 ? "chat.typing.one" : "chat.typing.many",
            ("names", string.Join(", ", _typingNames)))
        : IsLoading ? Strings.Get("chat.loadingMessages")
        : string.IsNullOrWhiteSpace(_session.Description) ? Strings.Get("session.type.chat") : _session.Description.Trim();

    public bool IsTyping => _typingNames.Count > 0;

    private IReadOnlyList<string> _typingNames = [];

    public void SetTypingNames(IReadOnlyList<string> names)
    {
        _typingNames = names;
        this.RaisePropertyChanged(nameof(IsTyping));
        UpdateTexts();
    }

    private ChatSessionModel _session;
    private readonly ReactiveCommand<RxVoid, RxVoid> _openInfoCommand;
    private bool _isInfoOpen;

    public ChatStatusBarVM(ChatSessionModel sessionModel, ReactiveCommand<int, RxVoid>? viewProfile = null)
    {
        _session = sessionModel;
        _viewProfile = viewProfile;
        _openInfoCommand = ReactiveCommand.CreateFromTask(OpenInfoAsync);
        // Opening a dialog must not disable or dim the header for the dialog's lifetime.
        OpenInfoCommand = ReactiveCommand.Create(() =>
        {
            if (!_isInfoOpen)
                _openInfoCommand.Execute().Subscribe();
        });
    }

    public void ApplySession(ChatSessionModel session)
    {
        _session = session;
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(AvatarUrl));
        this.RaisePropertyChanged(nameof(PeerKind));
        UpdateTexts();
    }

    private async Task OpenInfoAsync()
    {
        if (IsDirect)
        {
            if (_peer != null) _viewProfile?.Execute(_peer.Id).Subscribe();
            return;
        }
        if (_isInfoOpen)
            return;

        _isInfoOpen = true;
        try
        {
            using var info = new ChatInfoWindowVM(_session);
            await ShowInfo.Handle(info);
        }
        finally
        {
            _isInfoOpen = false;
        }
    }

    /// <summary>
    /// Puts the texts into the language that has just been chosen.
    /// </summary>
    public void UpdateTexts()
    {
        this.RaisePropertyChanged(nameof(StatusText));
        Viewers?.UpdateTexts();
    }

    public void Dispose()
    {
        if (_callCoordinator != null)
        {
            _callCoordinator.ChatCallChanged -= OnChatCallChanged;
            _callCoordinator.StateChanged -= OnCallConnectionChanged;
        }
        CallCommand?.Dispose();
        OpenInfoCommand.Dispose();
        _openInfoCommand.Dispose();
        if (Viewers != null) Viewers.PropertyChanged -= OnViewersChanged;
        Viewers?.Dispose();
    }
}
