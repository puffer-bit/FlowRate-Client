using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Sessions;
using Client.Services;
using Client.ViewModels.People;
using ReactiveUI;
using Shared.Enums;
using Shared.Validation;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Forward;

/// <summary>
/// The window that forwards a message: the chats it goes to, and a word to go before it. It closes once the message
/// is in every picked chat; the chats that did not take it stay picked for another try.
/// </summary>
public sealed class ForwardMessageVM : ReactiveObject, IDisposable
{
    public const int MaxChats = 10;

    // Several chats at once may be more than the server takes in a while, so the rest waits for its turn
    private const int MaxRateLimitRetries = 6;

    private readonly ICoordinatorSession _session;
    private readonly ForwardTargets _targets;
    private readonly PersonGroupVM _chatsTitle = new("forward.group.chats");
    private readonly PersonGroupVM _channelsTitle = new("forward.group.channels");
    private readonly PersonGroupVM _contactsTitle = new("people.group.contacts");
    private readonly List<ForwardTargetVM> _sent = [];
    private readonly CompositeDisposable _disposables = new();
    private bool _isDisposed;

    public ForwardSource Source { get; }

    /// <summary><see cref="PersonGroupVM"/> and <see cref="ForwardTargetVM"/>.</summary>
    public ObservableCollection<object> Rows { get; } = [];

    /// <summary>The chats that have the message now.</summary>
    public IReadOnlyList<ForwardTargetVM> Sent => _sent;

    public string Search
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value ?? string.Empty);
            Refresh();
        }
    } = string.Empty;

    /// <summary>Goes as a message of the user's own before the forwarded one.</summary>
    public string Comment
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value ?? string.Empty);
    } = string.Empty;

    public int CommentMaxLength => Limits.ChatTextMaxLength;

    public int PickedCount => _targets.All.Count(target => target.IsPicked);
    public string SendText => PickedCount == 0
        ? Strings.Get("forward.send")
        : $"{Strings.Get("forward.send")} · {PickedCount}";

    public bool IsEmpty => Rows.Count == 0;
    private bool HasSearch => Search.Trim().Length > 0;
    public string EmptyTitle => Strings.Get(HasSearch ? "people.empty.search.title" : "forward.empty.title");
    public string EmptyText => Strings.Get(HasSearch ? "forward.empty.search.text" : "forward.empty.text");

    public bool IsBusy { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? Error { get; private set => this.RaiseAndSetIfChanged(ref field, value); }

    public ReactiveCommand<ForwardTargetVM, RxVoid> PickCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }
    public Interaction<RxVoid, RxVoid> CloseWindow { get; } = new();

    /// <summary>How long to wait when the server takes no more for now.</summary>
    public TimeSpan RateLimitPause { get; init; } = TimeSpan.FromSeconds(3);

    public ForwardMessageVM(ICoordinatorSession session, ForwardSource source, ForwardTargets targets)
    {
        _session = session;
        _targets = targets;
        Source = source;

        var idle = this.WatchProperty(nameof(IsBusy), vm => vm.IsBusy).Select(busy => !busy);
        PickCommand = ReactiveCommand.Create<ForwardTargetVM>(Toggle, idle);
        SendCommand = ReactiveCommand.CreateFromTask(SendAsync,
            this.WatchProperties(nameof(IsBusy), nameof(PickedCount)).Select(vm => !vm.IsBusy && vm.PickedCount > 0));
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync, idle);
        _disposables.Add(PickCommand);
        _disposables.Add(SendCommand);
        _disposables.Add(CloseCommand);

        Strings.LanguageChanged += OnLanguageChanged;
        Refresh();
    }

    /// <summary>Enter in the search field takes the first chat found.</summary>
    public void PickFirst()
    {
        if (!IsBusy && Rows.OfType<ForwardTargetVM>().FirstOrDefault(target => target.CanPick) is { } first)
            Toggle(first);
    }

    private void Toggle(ForwardTargetVM target)
    {
        if (!target.CanPick)
            return;
        target.IsPicked = !target.IsPicked;
        Error = null;
        RefreshPicked();
    }

    private void RefreshPicked()
    {
        var isFull = PickedCount >= MaxChats;
        foreach (var target in _targets.All)
            target.CanPick = !_sent.Contains(target) && (target.IsPicked || !isFull);
        this.RaisePropertyChanged(nameof(PickedCount));
        this.RaisePropertyChanged(nameof(SendText));
    }

    private void Refresh()
    {
        Rows.Clear();
        Add(_chatsTitle, _targets.Chats);
        Add(_channelsTitle, _targets.Channels);
        Add(_contactsTitle, _targets.Contacts);
        this.RaisePropertyChanged(nameof(IsEmpty));
        this.RaisePropertyChanged(nameof(EmptyTitle));
        this.RaisePropertyChanged(nameof(EmptyText));

        void Add(PersonGroupVM title, IReadOnlyList<ForwardTargetVM> targets)
        {
            var found = targets.Where(target =>
                target.Name.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
            if (found.Count > 0)
                Rows.Add(title);
            foreach (var target in found)
                Rows.Add(target);
        }
    }

    private async Task SendAsync()
    {
        if (IsBusy)
            return;

        Error = null;
        IsBusy = true;
        var refused = new List<(ForwardTargetVM Target, ErrorCode Code)>();
        try
        {
            foreach (var target in _targets.All.Where(target => target.IsPicked).ToList())
            {
                if (await SendToAsync(target) is { } code)
                {
                    refused.Add((target, code));
                    if (ConcernsEveryChat(code))
                        break;
                    continue;
                }

                target.IsPicked = false;
                _sent.Add(target);
            }
        }
        finally
        {
            IsBusy = false;
        }

        if (_isDisposed)
            return;
        RefreshPicked();
        if (refused.Count == 0)
        {
            await CloseAsync();
            return;
        }

        Error = Strings.Format("forward.failed",
            ("names", string.Join(", ", refused.Select(entry => entry.Target.Name))),
            ("reason", ReasonOf(refused[0].Code)));
    }

    /// <returns>Why the message is not in the chat, or null when it is.</returns>
    private async Task<ErrorCode?> SendToAsync(ForwardTargetVM target)
    {
        if (target.ChatId == null)
        {
            var created = await RetryAsync(() => _session.CreateConversation(new NewSessionModel("Direct",
                _session.GetCurrentUser().Id,
                new NewChatSessionOptions(Kind: ChatKind.Direct, MemberIds: [target.ContactId!.Value]))), result => result.Error);
            if (!created.IsSuccess)
                return created.Error;
            target.ChatId = created.Value.Id;
        }

        var chatId = target.ChatId.Value;
        if (Comment.Trim() is { Length: > 0 } comment && !target.IsCommentSent)
        {
            var message = new NewChatMessage
            {
                ChatId = chatId,
                SenderUserId = _session.GetCurrentUser().Id,
                SentTime = DateTimeOffset.UtcNow,
                TextContent = new ChatTextContent { Text = comment },
                ClientMessageId = target.CommentMessageId
            };
            var commented = await RetryAsync(() => _session.SendChatMessage(message, isQuiet: true), result => result.Error);
            if (commented.Error is { } refusal)
                return refusal;
            target.IsCommentSent = true;
        }

        return (await RetryAsync(() => _session.ForwardChatMessage(chatId, Source.Message.ChatId, Source.Message.Id,
            target.ForwardedMessageId), result => result.Error)).Error;
    }

    private async Task<T> RetryAsync<T>(Func<Task<T>> send, Func<T, ErrorCode?> errorOf)
    {
        for (var attempt = 0;; attempt++)
        {
            var result = await send();
            if (errorOf(result) != ErrorCode.RateLimited || attempt == MaxRateLimitRetries || _isDisposed)
                return result;
            await Task.Delay(RateLimitPause);
        }
    }

    // About the message, the server or the connection: another chat would end the same
    private static bool ConcernsEveryChat(ErrorCode code) => code is ErrorCode.MessageNotFound or ErrorCode.AttachmentInvalid
        or ErrorCode.StorageFull or ErrorCode.TimedOut or ErrorCode.NotConnected or ErrorCode.RateLimited
        or ErrorCode.UserFrozen or ErrorCode.FeatureDisabled or ErrorCode.UnsupportedRequest;

    private static string ReasonOf(ErrorCode code) => Strings.Get(code switch
    {
        ErrorCode.MessageNotFound => "forward.error.deleted",
        ErrorCode.AttachmentInvalid => "forward.error.fileLost",
        ErrorCode.StorageFull => "forward.error.storageFull",
        ErrorCode.TimedOut or ErrorCode.NotConnected => "forward.error.connection",
        ErrorCode.RateLimited => "forward.error.tooOften",
        ErrorCode.AttachmentsNotAllowed => "forward.error.noFiles",
        ErrorCode.InsufficientPermissions or ErrorCode.ChatReadOnly or ErrorCode.UserNotFound
            or ErrorCode.ChatNotFound or ErrorCode.UserFrozen => "forward.error.noAccess",
        _ => "forward.error.refused"
    });

    private async Task CloseAsync() => await CloseWindow.Handle(RxVoid.Default);

    private void OnLanguageChanged()
    {
        _chatsTitle.UpdateTexts();
        _channelsTitle.UpdateTexts();
        _contactsTitle.UpdateTexts();
        this.RaisePropertyChanged(nameof(SendText));
        this.RaisePropertyChanged(nameof(EmptyTitle));
        this.RaisePropertyChanged(nameof(EmptyText));
    }

    public void Dispose()
    {
        _isDisposed = true;
        Strings.LanguageChanged -= OnLanguageChanged;
        _disposables.Dispose();
    }
}
