using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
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
/// A window that sends something to several chats: the chats by sections and with a search, and a comment to go along.
/// It closes once every picked chat has it; the chats that did not take it stay picked for another try.
/// </summary>
public abstract class ChatTargetsVM : ReactiveObject, IDisposable
{
    public const int MaxChats = 10;

    // Several chats at once may be more than the server takes in a while, so the rest waits for its turn
    private const int MaxRateLimitRetries = 6;

    private readonly List<ForwardTargetVM> _sent = [];
    private readonly PersonGroupVM _chatsTitle = new("forward.group.chats");
    private readonly PersonGroupVM _channelsTitle = new("forward.group.channels");
    private readonly PersonGroupVM _contactsTitle = new("people.group.contacts");

    protected ICoordinatorSession Session { get; }
    protected CompositeDisposable Disposables { get; } = new();
    protected bool IsDisposed { get; private set; }

    protected ForwardTargets Targets
    {
        get;
        set
        {
            field = value;
            Refresh();
        }
    }

    /// <summary><see cref="PersonGroupVM"/> and <see cref="ForwardTargetVM"/>.</summary>
    public ObservableCollection<object> Rows { get; } = [];

    public string Search
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value ?? string.Empty);
            Refresh();
        }
    } = string.Empty;

    public bool IsEmpty => Rows.Count == 0;
    private bool HasSearch => Search.Trim().Length > 0;
    public string EmptyTitle => Strings.Get(HasSearch ? "people.empty.search.title" : "forward.empty.title");
    public string EmptyText => Strings.Get(HasSearch ? "forward.empty.search.text" : "forward.empty.text");

    /// <summary>What is sent, as the window quotes it.</summary>
    public abstract string QuoteTitle { get; }
    public abstract string? QuoteText { get; }

    public string Comment
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value ?? string.Empty);
    } = string.Empty;

    public int CommentMaxLength => Limits.ChatTextMaxLength;

    /// <summary>The chats that have it now.</summary>
    public IReadOnlyList<ForwardTargetVM> Sent => _sent;

    public int PickedCount => Targets.All.Count(target => target.IsPicked);
    public string SendText => PickedCount == 0 ? Strings.Get(SendKey) : $"{Strings.Get(SendKey)} · {PickedCount}";
    protected abstract string SendKey { get; }
    protected abstract string FailedKey { get; }

    public bool IsBusy { get; private set => this.RaiseAndSetIfChanged(ref field, value); }
    public string? Error { get; protected set => this.RaiseAndSetIfChanged(ref field, value); }

    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }
    public Interaction<RxVoid, RxVoid> CloseWindow { get; } = new();

    /// <summary>How long to wait when the server takes no more for now.</summary>
    public TimeSpan RateLimitPause { get; init; } = TimeSpan.FromSeconds(3);

    protected ChatTargetsVM(ICoordinatorSession session, ForwardTargets targets)
    {
        Session = session;
        Targets = targets;
        Strings.LanguageChanged += OnLanguageChanged;

        var idle = this.WatchProperty(nameof(IsBusy), vm => vm.IsBusy).Select(busy => !busy);
        SendCommand = ReactiveCommand.CreateFromTask(SendAsync,
            this.WatchProperties(nameof(IsBusy), nameof(PickedCount)).Select(vm => !vm.IsBusy && vm.PickedCount > 0));
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync, idle);
        Disposables.Add(SendCommand);
        Disposables.Add(CloseCommand);
    }

    /// <summary>
    /// A press on a chat. Not a command: one is busy for a moment after each run, and the second of two quick
    /// presses would be lost.
    /// </summary>
    public void Pick(ForwardTargetVM target)
    {
        if (IsBusy || !target.CanPick)
            return;
        target.IsPicked = !target.IsPicked;
        Error = null;
        RefreshPicked();
    }

    /// <summary>Enter in the search field takes the first chat found.</summary>
    public void PickFirst()
    {
        if (Rows.OfType<ForwardTargetVM>().FirstOrDefault(target => target.CanPick) is { } first)
            Pick(first);
    }

    protected void RefreshPicked()
    {
        var isFull = PickedCount >= MaxChats;
        foreach (var target in Targets.All)
            target.CanPick = !_sent.Contains(target) && (target.IsPicked || !isFull);
        this.RaisePropertyChanged(nameof(PickedCount));
        this.RaisePropertyChanged(nameof(SendText));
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
            foreach (var target in Targets.All.Where(target => target.IsPicked).ToList())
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

        if (IsDisposed)
            return;
        RefreshPicked();
        if (refused.Count == 0)
        {
            await CloseAsync();
            return;
        }

        Error = Strings.Format(FailedKey,
            ("names", string.Join(", ", refused.Select(entry => entry.Target.Name))),
            ("reason", ReasonOf(refused[0].Code)));
    }

    /// <returns>Why the chat does not have it, or null when it does.</returns>
    protected abstract Task<ErrorCode?> SendToAsync(ForwardTargetVM target);

    /// <summary>Makes the chat with a contact there is none with yet.</summary>
    protected async Task<ErrorCode?> EnsureChatAsync(ForwardTargetVM target)
    {
        if (target.ChatId != null)
            return null;

        var created = await RetryAsync(() => Session.CreateConversation(new NewSessionModel("Direct",
            Session.GetCurrentUser().Id,
            new NewChatSessionOptions(Kind: ChatKind.Direct, MemberIds: [target.ContactId!.Value]))), result => result.Error);
        if (!created.IsSuccess)
            return created.Error;
        target.ChatId = created.Value.Id;
        return null;
    }

    protected async Task<T> RetryAsync<T>(Func<Task<T>> send, Func<T, ErrorCode?> errorOf)
    {
        for (var attempt = 0;; attempt++)
        {
            var result = await send();
            if (errorOf(result) != ErrorCode.RateLimited || attempt == MaxRateLimitRetries || IsDisposed)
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

    private void Refresh()
    {
        Rows.Clear();
        Add(_chatsTitle, Targets.Chats);
        Add(_channelsTitle, Targets.Channels);
        Add(_contactsTitle, Targets.Contacts);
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
        IsDisposed = true;
        Strings.LanguageChanged -= OnLanguageChanged;
        Disposables.Dispose();
    }
}
