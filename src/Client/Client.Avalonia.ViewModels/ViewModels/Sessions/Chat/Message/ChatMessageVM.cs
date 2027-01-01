using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Shared.Enums.User;
using Shared.Models.DataTransferObjects.ChatSession.Messages;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.Services;
using Client.ViewModels.People;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Chat;

public sealed class ChatMessageVM : ReactiveObject, IMessageListItemVM, Client.Avalonia.Controls.Chat.IChatOpenTraceItem
{
    string Client.Avalonia.Controls.Chat.IChatOpenTraceItem.TraceDescription
    {
        get
        {
            if (IsSystem)
                return "system";

            var parts = new List<string> { Message.IsMine ? "mine" : "other's" };
            if (Message.IsDeleted)
                parts.Add("deleted");
            if (Body is { } body)
                parts.Add(IsJumboEmoji ? "jumbo emoji" : $"text {body.Text.Length} chars, {body.Text.Count(c => c == '\n') + 1} lines, {body.Mentions.Count} mentions");
            else if (HasText)
                parts.Add("text not rendered yet");
            if (HasReply)
                parts.Add("reply");
            if (IsForwarded)
                parts.Add("forwarded");
            if (HasCommandResult)
                parts.Add("command result");
            if (Message.LinkPreview != null)
                parts.Add("link preview");
            if (_appLink != null)
                parts.Add("app link");
            if (HasImages)
                parts.Add($"{Images.Count} images");
            if (HasFiles)
                parts.Add($"{Files.Count} files ({Files.Count(file => file.IsMedia)} media)");
            if (HasReactions)
                parts.Add($"{Message.Reactions.Count} reactions");
            if (IsPinned)
                parts.Add("pinned");
            return string.Join(", ", parts);
        }
    }

    public DateTimeOffset LocalSentTime => Message.SentTime.ToLocalTime();

    private static readonly TimeSpan HighlightDuration = TimeSpan.FromSeconds(1.5);

    public ChatMessageModel Message
    {
        get;
        set
        {
            ChatMessageModel? previous = field;
            if (ReferenceEquals(previous, value))
                return;

            var result = value.TextContent?.CommandResult;
            if (result != CommandResult?.Result)
            {
                CommandResult?.Finish();
                CommandResult = result != null && result.IsValid() ? new ChatCommandResultVM(result) : null;
                this.RaisePropertyChanged(nameof(CommandResult));
                this.RaisePropertyChanged(nameof(HasCommandResult));
                this.RaisePropertyChanged(nameof(WithCommandResult));
            }
            this.RaiseAndSetIfChanged(ref field, value);

            // The first model is read by the bindings as they attach; a later one raises only what it changed.
            // What a message is (system or not, when it was sent) stays with it
            if (previous == null)
            {
                SystemParts = ChatSystemMessageText.Parts(value, _ => null);
                Reactions.Refresh();
                return;
            }

            bool textChanged = previous.TextContent?.Text != value.TextContent?.Text
                               || previous.TextContent?.CommandResult != value.TextContent?.CommandResult
                               || !previous.MentionedUserIds.SequenceEqual(value.MentionedUserIds)
                               || previous.MentionsEveryone != value.MentionsEveryone
                               || previous.MentionsHere != value.MentionsHere;
            bool accessChanged = previous.IsDeleted != value.IsDeleted || previous.IsReadOnly != value.IsReadOnly
                                 || previous.IsMine != value.IsMine;

            if (textChanged)
            {
                this.RaisePropertyChanged(nameof(HasText));
                this.RaisePropertyChanged(nameof(HasPlainText));
                this.RaisePropertyChanged(nameof(IsMediaEnd));
                this.RaisePropertyChanged(nameof(IsMediaOnly));
                this.RaisePropertyChanged(nameof(IsMediaLead));
                this.RaisePropertyChanged(nameof(IsMentioningMe));
            }
            if (textChanged || accessChanged)
            {
                this.RaisePropertyChanged(nameof(CanEdit));
                _appLink = null;
                _isAppLinkRead = false;
                this.RaisePropertyChanged(nameof(AppLink));
                this.RaisePropertyChanged(nameof(HasAppLink));
            }
            if (accessChanged)
            {
                Reactions.RefreshAccess();
                Delivery.RefreshAccess();
                this.RaisePropertyChanged(nameof(CanDelete));
                this.RaisePropertyChanged(nameof(CanDeleteStored));
                this.RaisePropertyChanged(nameof(CanCancelSend));
                this.RaisePropertyChanged(nameof(CanPin));
                this.RaisePropertyChanged(nameof(CanForward));
            }
            if (previous.IsPinned != value.IsPinned)
            {
                this.RaisePropertyChanged(nameof(IsPinned));
                this.RaisePropertyChanged(nameof(ShowsPinItem));
                this.RaisePropertyChanged(nameof(ShowsUnpinItem));
            }
            if (!SameReactions(previous.Reactions, value.Reactions))
            {
                Reactions.OnReactionsChanged();
                this.RaisePropertyChanged(nameof(HasReactions));
                this.RaisePropertyChanged(nameof(WithReactions));
            }
            if (accessChanged || previous.LinkPreview != value.LinkPreview)
            {
                // The card is made anew only for another preview: the same one keeps its loaded picture
                if (_linkPreview != null && (value.IsDeleted || _linkPreview.Preview.Id != value.LinkPreview?.Id))
                    _linkPreview = null;
                this.RaisePropertyChanged(nameof(LinkPreview));
                this.RaisePropertyChanged(nameof(HasLinkPreview));
            }
        }
    }

    private static bool SameReactions(List<ChatReaction> previous, List<ChatReaction> current)
    {
        if (previous.Count != current.Count)
            return false;
        for (int index = 0; index < previous.Count; index++)
        {
            if (previous[index].UserId != current[index].UserId || previous[index].Emoji != current[index].Emoji
                || previous[index].ReactedAt != current[index].ReactedAt)
                return false;
        }
        return true;
    }

    private ChatAppLinkVM? _appLink;
    private bool _isAppLinkRead;

    /// <summary>The card of the first <c>flowrate://</c> link of the text, made on the client.</summary>
    public ChatAppLinkVM? AppLink
    {
        get
        {
            if (_isAppLinkRead)
                return _appLink;

            _isAppLinkRead = true;
            return _appLink = Message.IsDeleted || Message.TextContent?.CommandResult != null
                ? null
                : ChatAppLinkVM.FromText(Message.TextContent?.Text);
        }
    }

    public bool HasAppLink => AppLink != null;

    private ChatLinkPreviewVM? _linkPreview;

    /// <summary>Makes the card of a link preview; without it a message shows none.</summary>
    public Func<ChatLinkPreview, ChatLinkPreviewVM>? CreateLinkPreview { get; init; }

    /// <summary>The card of the link of the text, once the server has put its preview into the message.</summary>
    public ChatLinkPreviewVM? LinkPreview =>
        _linkPreview ??= Message.LinkPreview is { } preview && CreateLinkPreview != null && !Message.IsDeleted
            ? CreateLinkPreview(preview)
            : null;

    public bool HasLinkPreview => LinkPreview != null;

    public bool IsSystem => Message.IsSystem;
    public ChatSystemEventKind SystemEventKind => Message.IsSystem && Message.SystemContent?.IsValid() == true
        ? Message.SystemContent.Kind : 0;
    public IReadOnlyList<ChatSystemMessagePart> SystemParts
    {
        get;
        set
        {
            // Built anew with every name change: the same parts are no change for the view
            if (field.SequenceEqual(value))
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(SystemText));
        }
    } = [];
    public string SystemText => string.Concat(SystemParts.Select(part => part.Text));
    public ReactiveCommand<int, RxVoid> OpenSystemUserCommand => _viewProfileCommand;

    /// <summary>
    /// The text as it is shown, with its mentions written as names. Null until the chat renders it,
    /// and for a message without text.
    /// </summary>
    public ChatMessageBody? Body
    {
        get;
        set
        {
            // Compared by content: rendered again with the same names, it is no change for the view
            if (Equals(field, value))
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsJumboEmoji));
            this.RaisePropertyChanged(nameof(IsMetaBelow));
        }
    }

    /// <summary>
    /// In a bubble the time goes under the text, at the right, instead of after its last word: for large emoji
    /// alone in the bubble, and for a text that ends with a code block, whose box it would cover.
    /// </summary>
    public bool IsMetaBelow => Body is { } body
        && ((IsJumboEmoji && !HasReply && !IsForwarded && !HasAlbum && !HasFiles) || EndsWithCodeBlock(body));

    private static bool EndsWithCodeBlock(ChatMessageBody body)
    {
        var document = ChatMarkdown.Render(body);
        int end = document.Text.TrimEnd().Length;
        return end > 0 && document.Styles.Any(span =>
            span.Style.HasFlag(ChatTextStyle.CodeBlock) && span.Start + span.Length >= end);
    }

    /// <summary>
    /// The text is a few emoji alone and is shown large.
    /// </summary>
    public bool IsJumboEmoji => ChatEmoji.IsJumbo(Body?.Text);

    /// <summary>
    /// A message that calls the current user, by name or as one of everyone; the user's own included.
    /// </summary>
    public bool IsMentioningMe => Message.Mentions(_currentUserId);

    /// <summary>
    /// Only the author may change a message, and only its text; the words of a forwarded one are of someone else.
    /// </summary>
    public bool CanEdit => !IsOutgoing && !IsForwarded && Message.TextContent?.CommandResult == null && Message is { IsMine: true, IsReadOnly: false, IsSystem: false, TextContent: not null };

    /// <summary>A message on its way can be answered once the server has it.</summary>
    public bool CanReply => !IsOutgoing && !IsSystem;

    /// <summary>Opens the window with the chats to forward the message to.</summary>
    public Func<ChatMessageVM, Task>? Forward { get; init; }

    /// <summary>The server forwards messages and is connected.</summary>
    public Func<bool>? IsForwardingAvailable { get; init; }

    public bool CanForward => Forward != null && !IsOutgoing && !IsSystem && !Message.IsDeleted
        && (HasText || HasImages || HasFiles) && IsForwardingAvailable?.Invoke() == true;

    public void StartForward() => _ = StartForwardAsync();

    private async Task StartForwardAsync()
    {
        await CloseFlyoutAsync();
        if (CanForward)
            await Forward!(this);
    }

    /// <summary>The roles of the current user let it delete messages of others.</summary>
    public bool CanManageMessages
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanDelete));
            this.RaisePropertyChanged(nameof(CanDeleteStored));
            this.RaisePropertyChanged(nameof(CanPin));
        }
    }

    public bool IsPinned => Message.IsPinned;
    public bool IsPinAllowed { get; set; }
    public string? PinError
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasPinError));
        }
    }
    public bool HasPinError => PinError != null;
    private bool _settingPin;
    public bool CanPinInDirectChat { get; init; }
    public bool CanPin => SetPinned != null && (CanManageMessages || CanPinInDirectChat) && IsPinAllowed && !Message.IsSystem && !Message.IsDeleted
                          && _composer is { IsConnected: true };
    public Func<bool, Task<bool>>? SetPinned { get; init; }
    public void TogglePinned() => _ = TogglePinnedAsync();
    private async Task TogglePinnedAsync()
    {
        await CloseFlyoutAsync();
        await SetPinStateAsync(!IsPinned);
    }

    public Task UnpinAsync() => SetPinStateAsync(false);

    private async Task SetPinStateAsync(bool pinned)
    {
        if (!CanPin || SetPinned == null || _settingPin || IsPinned == pinned) return;
        _settingPin = true;
        PinError = null;
        try
        {
            if (!await SetPinned(pinned)) PinError = Strings.Get("chat.pinned.failed");
        }
        catch { PinError = Strings.Get("chat.pinned.failed"); }
        finally { _settingPin = false; }
    }

    /// <summary>In a server channel roles rank, as for kicks and bans; in a private chat they do not.</summary>
    public bool IsServerChannel { get; init; }

    /// <summary>The highest role of the current user is above the author's. Unknown roles count as the everyone role.</summary>
    public bool OutranksSender
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanDelete));
            this.RaisePropertyChanged(nameof(CanDeleteStored));
        }
    }

    /// <summary>
    /// The author deletes their messages; roles that manage messages delete those of others, in a server channel
    /// only of authors below them. One on its way is given up.
    /// </summary>
    public bool CanDelete => IsOutgoing
        ? Outgoing!.State != ChatOutgoingState.Sending
        : Message is { IsSystem: false }
          && (Message.IsMine || CanManageMessages && (!IsServerChannel || OutranksSender));

    // --- A message of this client on its way to the server ---

    /// <summary>
    /// Sent from this client and not yet taken by the server; the stored message replaces this one. Null for every
    /// message the server has.
    /// </summary>
    public ChatOutgoingMessage? Outgoing
    {
        get;
        init
        {
            field = value;
            if (value != null)
                value.PropertyChanged += OnOutgoingChanged;
        }
    }

    public bool IsOutgoing => Outgoing != null;

    /// <summary>In a direct chat the bubbles show no names or avatars: there are only two people.</summary>
    public bool IsDirectChat { get; init; }

    /// <summary>On its way: the clock instead of the receipt.</summary>
    public bool IsSending => Outgoing is { IsFailed: false };

    /// <summary>Did not go: the red mark instead of the receipt, which opens what can be done about it.</summary>
    public bool IsSendFailed => Outgoing is { IsFailed: true };

    public string? OutgoingStatusText => Outgoing?.StatusText;

    /// <summary>The files of the message on its way, with their compression and upload.</summary>
    public IReadOnlyList<ChatAttachmentVM> OutgoingAttachments => Outgoing?.Attachments ?? [];
    public bool HasOutgoingAttachments => OutgoingAttachments.Count > 0;
    public ChatMessageVM? WithOutgoingAttachments => HasOutgoingAttachments ? this : null;
    public IReadOnlyList<ChatAttachmentVM> OutgoingImages => _outgoingImages ??= LayOutOutgoingImages();
    private IReadOnlyList<ChatAttachmentVM>? _outgoingImages;

    // The pictures and videos on their way stand where the stored ones will, by the shape of their thumbnails,
    // so the bubble keeps its size when the server's copy replaces it
    private IReadOnlyList<ChatAttachmentVM> LayOutOutgoingImages()
    {
        var images = OutgoingAttachments.Where(a => a.IsImage || a.IsVideo).ToList();
        var tiles = ChatAlbumLayout.Arrange(images
            .Select(image => image.Thumbnail?.Size is { Width: > 0, Height: > 0 } size
                ? (size.Width * 1000 / size.Height, 1000.0)
                : (0.0, 0.0))
            .ToList());
        for (int i = 0; i < images.Count; i++)
        {
            images[i].TileWidth = tiles[i].Width;
            images[i].TileHeight = tiles[i].Height;
            images[i].TileMargin = new global::Avalonia.Thickness(tiles[i].X, tiles[i].Y, 0, 0);
        }
        var extent = ChatAlbumLayout.Extent(tiles);
        OutgoingAlbumWidth = extent.Width;
        OutgoingAlbumHeight = extent.Height;
        return images;
    }

    /// <summary>The size of the album of pictures on their way.</summary>
    public double OutgoingAlbumWidth
    {
        get
        {
            _ = OutgoingImages;
            return field;
        }
        private set;
    }

    /// <inheritdoc cref="OutgoingAlbumWidth"/>
    public double OutgoingAlbumHeight
    {
        get
        {
            _ = OutgoingImages;
            return field;
        }
        private set;
    }
    public IReadOnlyList<ChatAttachmentVM> OutgoingFiles => OutgoingAttachments.Where(a => !a.IsImage && !a.IsVideo).ToList();
    public bool HasOutgoingImages => OutgoingAttachments.Any(a => a.IsImage || a.IsVideo);
    public bool HasOutgoingFiles => OutgoingAttachments.Any(a => !a.IsImage && !a.IsVideo);

    public bool CanRetrySend => Outgoing is { IsFailed: true, CanRetry: true };

    // The menu: pins and deletion are for messages the server has; one on its way is given up instead
    public bool ShowsPinItem => !IsOutgoing && !IsPinned;
    public bool ShowsUnpinItem => !IsOutgoing && IsPinned;
    public bool CanDeleteStored => !IsOutgoing && CanDelete;
    public bool CanCancelSend => IsOutgoing && CanDelete;
    public bool CanTakeBack => Outgoing != null && Outgoing.State != ChatOutgoingState.Sending;

    public Action? RetryOutgoing { get; init; }
    public Action? CancelOutgoing { get; init; }
    public Action? TakeBackOutgoing { get; init; }

    public void RetrySend() => _ = RunOutgoingAsync(RetryOutgoing);
    public void TakeBack() => _ = RunOutgoingAsync(TakeBackOutgoing);

    private async Task RunOutgoingAsync(Action? action)
    {
        await CloseFlyoutAsync();
        action?.Invoke();
    }

    /// <summary>The row of this message was replaced or left the chat: it follows its message no longer.</summary>
    public void DetachOutgoing()
    {
        if (Outgoing != null)
            Outgoing.PropertyChanged -= OnOutgoingChanged;
    }

    private void OnOutgoingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ChatOutgoingMessage.State) or nameof(ChatOutgoingMessage.Error)))
            return;
        this.RaisePropertyChanged(nameof(IsSending));
        this.RaisePropertyChanged(nameof(IsSendFailed));
        this.RaisePropertyChanged(nameof(OutgoingStatusText));
        this.RaisePropertyChanged(nameof(StatusTooltip));
        this.RaisePropertyChanged(nameof(CanRetrySend));
        this.RaisePropertyChanged(nameof(CanTakeBack));
        this.RaisePropertyChanged(nameof(CanDelete));
        this.RaisePropertyChanged(nameof(CanCancelSend));
    }

    /// <summary>The stored copy of a message shown before while on its way: it is on screen already.</summary>
    public bool ReplacesOutgoing { get; set; }

    /// <summary>
    /// Null until the author is resolved by the chat.
    /// </summary>
    public string? SenderName
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The author was deleted: the name is a placeholder and there is no profile to show.
    /// </summary>
    public bool IsSenderDeleted
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(CanWriteToSender));
        }
    }

    /// <summary>
    /// The avatar of the author, known together with the name.
    /// </summary>
    public string? SenderAvatarUrl
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The color of the highest colored role of the author, 0xRRGGBB; null keeps the usual one.
    /// </summary>
    public int? SenderColor
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>A person or a bot: a bot gets an icon next to its name.</summary>
    public UserKind SenderKind
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The message this one answers, or null when it is not a reply.
    /// </summary>
    public ChatReplyPreviewVM? Reply { get; }
    public bool HasReply => Reply != null;

    /// <summary>The sender passed on a message of someone else: a line above it names who wrote it.</summary>
    public bool IsForwarded => Message.IsForwarded;

    /// <summary>Who wrote the forwarded message; null until they are resolved by the chat.</summary>
    public string? ForwardedFromName
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>There is no profile to open anymore.</summary>
    public bool IsForwardedFromDeleted
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public void OpenForwardedProfile()
    {
        if (Message.ForwardedFromUserId is { } authorId && !IsForwardedFromDeleted)
            OpenUserProfile(authorId);
    }

    public IReadOnlyList<ChatImageVM> Images { get; }
    public bool HasImages => Images.Count > 0;

    /// <summary>The size of the album the images make (<see cref="ChatAlbumLayout"/>).</summary>
    public double AlbumWidth { get; }
    /// <inheritdoc cref="AlbumWidth"/>
    public double AlbumHeight { get; }

    /// <summary>The message shows pictures in an album, its own or the ones on their way.</summary>
    public bool HasAlbum => HasImages || HasOutgoingImages;

    /// <summary>
    /// A bubble with an album is as wide as the album: its text wraps under it rather than widening it.
    /// The padding of the bubble is added in the view.
    /// </summary>
    public double AlbumBubbleWidth => Math.Max(AlbumWidth, HasOutgoingImages ? OutgoingAlbumWidth : 0);

    /// <summary>
    /// Pictures open the bubble: nothing quoted above them, so they meet its top edge where no name stands
    /// over them either.
    /// </summary>
    public bool IsMediaLead => HasAlbum && !HasReply && !IsForwarded && !HasCommandResult;

    /// <summary>
    /// Pictures close the bubble: no text and no file follow them, so the time and the mark lie on them.
    /// </summary>
    public bool IsMediaEnd => HasAlbum && !HasPlainText && !HasFiles && !HasOutgoingFiles;

    /// <summary>
    /// Only pictures and videos, without text or other files: the bubble goes without its tail, as the picture
    /// itself is the message.
    /// </summary>
    public bool IsMediaOnly => !HasPlainText && !HasCommandResult && !HasOutgoingFiles
        && (HasAlbum || HasFiles) && Files.All(file => file.IsVideo);

    /// <summary>The files of the message that are downloaded rather than shown.</summary>
    public IReadOnlyList<ChatFileVM> Files { get; }
    public bool HasFiles => Files.Count > 0;
    public bool HasText => Message.TextContent != null;
    public ChatCommandResultVM? CommandResult { get; private set; }
    public bool HasCommandResult => CommandResult != null;
    public bool HasPlainText => HasText && !HasCommandResult;

    /// <returns>Whether the row rises into its place: not for the stored copy of a message shown already.</returns>
    public bool TakeLiveArrival()
    {
        if (!IsNew) return false;
        IsNew = false;
        CommandResult?.Play();
        return !ReplacesOutgoing;
    }

    public bool IsSequenceStart
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsSequenceEnd
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The author is blocked by the current user and the chat hides their messages: a channel or a group, not
    /// a direct chat. Changed through <see cref="ChatTimeline.Refold"/>.
    /// </summary>
    public bool IsFromBlocked
    {
        get;
        set
        {
            if (field == value)
                return;
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(AsBlocked));
        }
    }

    /// <summary>The last message of its run of blocked ones, where their common plate ends.</summary>
    public bool IsBlockedRunEnd
    {
        get;
        internal set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The line the message is folded into.</summary>
    internal ChatBlockedRunVM? BlockedRun { get; set; }

    public bool IsFlyoutOpen
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Briefly set after the chat jumped to this message, so the user sees where they landed.
    /// </summary>
    public bool IsHighlighted
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Arrived while the chat was open, as opposed to loaded with the history. The view plays the
    /// appear animation for such a message once and clears the flag, so scrolling it out of view
    /// and back does not play it again.
    /// </summary>
    public bool IsNew { get; set; }

    /// <summary>
    /// Asked by the view before it opens a link of the message; false leaves the link closed.
    /// </summary>
    public Func<Uri, Task<bool>> ConfirmOpenLink { get; }

    private Task CloseFlyoutAsync() => Menu.CloseAsync();

    public ReactiveCommand<RxVoid, RxVoid> OpenReplyCommand { get; }

    public bool IsPinnedListItem { get; internal set; }

    public void GoToMessage() => _ = GoToMessageAsync();

    private async Task GoToMessageAsync()
    {
        await CloseFlyoutAsync();
        _jumpToMessageCommand.Execute(Message.Id).Subscribe();
    }

    private readonly ReactiveCommand<int, RxVoid> _jumpToMessageCommand;
    private readonly ReactiveCommand<ChatMessageModel, RxVoid> _replyCommand;
    private readonly ReactiveCommand<ChatMessageModel, RxVoid> _editCommand;
    private readonly ReactiveCommand<ChatMessageModel, RxVoid> _deleteCommand;
    private readonly ReactiveCommand<int, RxVoid> _viewProfileCommand;
    private readonly ReactiveCommand<int, RxVoid>? _openDirectChatCommand;
    private readonly ChatComposerVM? _composer;

    /// <summary>The reactions of the message and putting one.</summary>
    public MessageReactionsVM Reactions { get; }

    /// <summary>What the message menu acts on, and the copying and saving of it.</summary>
    public MessageMenuVM Menu { get; } = new();

    /// <summary>The read receipt and the readers list of an own message.</summary>
    public MessageDeliveryVM Delivery { get; }

    /// <summary>What the mark next to an own message means: how it goes while on its way, then its receipt.</summary>
    public string? StatusTooltip => IsOutgoing ? OutgoingStatusText : Delivery.HasStatus ? Delivery.Tooltip : null;

    public bool HasReactions => Message.Reactions.Count > 0;

    // ----- The parts of a row that a view builds only for a message that has them -----
    // Each is the message itself while it has the part, else null: a content presenter bound to it
    // makes the part from its template for a value and nothing for null, where a hidden part would
    // be built, styled and bound for every message all the same

    public ChatMessageVM? AsBlocked => IsFromBlocked ? this : null;
    public ChatMessageVM? AsSystem => IsSystem ? this : null;
    public ChatMessageVM? WithReply => HasReply ? this : null;
    public ChatMessageVM? WithForwarded => IsForwarded ? this : null;
    public ChatMessageVM? WithCommandResult => HasCommandResult ? this : null;
    public ChatMessageVM? WithImages => HasImages ? this : null;
    public ChatMessageVM? WithAlbum => HasAlbum ? this : null;
    public ChatMessageVM? WithFiles => HasFiles ? this : null;
    public ChatMessageVM? WithReactions => HasReactions ? this : null;

    public bool CanMentionUser => _composer is { CanWrite: true, IsConnected: true };

    public void MentionUser(int userId, string name) => _composer?.MentionUser(userId, name);

    public bool CanOpenDirectChat(int userId) => userId != _currentUserId && _openDirectChatCommand != null;
    public void OpenDirectChat(int userId) => _openDirectChatCommand?.Execute(userId).Subscribe();
    /// <summary>Contacts and blocking for the menus of the message; null where there is no chat, as in a preview.</summary>
    public RelationActions? Relations { get; init; }

    public void OpenUserProfile(int userId) => _viewProfileCommand.Execute(userId).Subscribe();

    private readonly int _currentUserId;
    private int _highlightVersion;

    public ChatMessageVM(ChatMessageModel messageModel, int currentUserId,
        ReactiveCommand<ChatMessageModel, RxVoid> replyCommand,
        ReactiveCommand<int, RxVoid> jumpToMessageCommand,
        ReactiveCommand<ChatMessageModel, RxVoid> editCommand,
        ReactiveCommand<ChatMessageModel, RxVoid> deleteCommand,
        ReactiveCommand<int, RxVoid> viewProfileCommand,
        Func<Uri, Task<bool>> confirmOpenLink,
        IReadOnlyList<ChatImageVM>? images = null,
        IReadOnlyList<ChatFileVM>? files = null,
        ChatComposerVM? composer = null,
        ReactiveCommand<int, RxVoid>? openDirectChatCommand = null)
    {
        ConfirmOpenLink = confirmOpenLink;
        _currentUserId = currentUserId;
        // The parts read the message, so they come before it
        Reactions = new MessageReactionsVM(() => Message, currentUserId, composer, CloseFlyoutAsync);
        Delivery = new MessageDeliveryVM(() => Message);
        Delivery.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MessageDeliveryVM.Tooltip))
                this.RaisePropertyChanged(nameof(StatusTooltip));
        };
        Message = messageModel;
        Images = images ?? [];
        Files = files ?? [];
        var album = ChatAlbumLayout.Extent(Images.Select(image =>
            new global::Avalonia.Rect(image.TileMargin.Left, image.TileMargin.Top, image.TileWidth, image.TileHeight)));
        AlbumWidth = album.Width;
        AlbumHeight = album.Height;
        Reply = messageModel.ReplyContent != null ? new ChatReplyPreviewVM(messageModel.ReplyContent) : null;
        _replyCommand = replyCommand;
        _editCommand = editCommand;
        _deleteCommand = deleteCommand;
        _jumpToMessageCommand = jumpToMessageCommand;
        _viewProfileCommand = viewProfileCommand;
        _openDirectChatCommand = openDirectChatCommand;
        _composer = composer;

        // A deleted original has nowhere to jump to
        OpenReplyCommand = ReactiveCommand.Create(OpenReply,
            Reply == null
                ? Observable.Return(false)
                : Reply.WatchProperty(nameof(ChatReplyPreviewVM.IsDeleted), reply => !reply.IsDeleted));
    }

    /// <summary>The rights of the user or the state of the chat changed.</summary>
    public void RefreshAccess()
    {
        Reactions.RefreshAccess();
        this.RaisePropertyChanged(nameof(CanPin));
        this.RaisePropertyChanged(nameof(CanForward));
        this.RaisePropertyChanged(nameof(CanReport));
    }

    // The flyout items are bound to these methods, so a message does not need commands of its own
    public void Delete() => _ = DeleteMessage();

    public void StartReply() => _ = StartReplyAsync();

    public void StartEdit() => _ = StartEditAsync();

    public void ViewProfile() => _ = ViewProfileAsync();

    /// <summary>The message menu offers a direct chat with the author: someone else, still there.</summary>
    public bool CanWriteToSender => !IsSenderDeleted && Relations?.IsBlocked(Message.SenderUserId) != true
        && CanOpenDirectChat(Message.SenderUserId);

    public void WriteToSender()
    {
        if (CanWriteToSender)
            OpenDirectChat(Message.SenderUserId);
    }

    /// <summary>The message menu blocks the author; unblocking is there for a message shown out of its fold.</summary>
    public bool CanBlockSender => !IsSenderDeleted && Relations?.CanBlock(Message.SenderUserId) == true;
    public bool CanUnblockSender => !IsSenderDeleted && Relations?.CanUnblock(Message.SenderUserId) == true;

    /// <summary>Opens the form that reports the message to the moderators.</summary>
    public Func<ChatMessageVM, Task>? Report { get; init; }

    /// <summary>The server takes reports and is connected.</summary>
    public Func<bool>? IsReportingAvailable { get; init; }

    public bool CanReport => Report != null && !Message.IsMine && !IsOutgoing && !IsSystem && !Message.IsDeleted
        && !IsSenderDeleted && IsReportingAvailable?.Invoke() == true;

    public void StartReport() => _ = StartReportAsync();

    private async Task StartReportAsync()
    {
        await CloseFlyoutAsync();
        if (CanReport)
            await Report!(this);
    }

    public void BlockSender() => _ = BlockSenderAsync();
    public void UnblockSender() => _ = UnblockSenderAsync();

    private async Task BlockSenderAsync()
    {
        await CloseFlyoutAsync();
        if (Relations != null)
            await Relations.Block(Message.SenderUserId, SenderName);
    }

    private async Task UnblockSenderAsync()
    {
        await CloseFlyoutAsync();
        if (Relations != null)
            await Relations.Unblock(Message.SenderUserId);
    }

    /// <summary>The relation with the author changed: the menu offers the opposite.</summary>
    public void RefreshRelation()
    {
        this.RaisePropertyChanged(nameof(CanBlockSender));
        this.RaisePropertyChanged(nameof(CanUnblockSender));
        this.RaisePropertyChanged(nameof(CanWriteToSender));
    }

    public void OpenSenderProfile()
    {
        if (!IsSenderDeleted)
            OpenUserProfile(Message.SenderUserId);
    }

    public void Highlight() => _ = HighlightAsync();

    private async Task HighlightAsync()
    {
        int version = ++_highlightVersion;
        IsHighlighted = true;

        await Task.Delay(HighlightDuration);

        // A newer jump to the same message restarts the highlight instead of cutting it short
        if (version == _highlightVersion)
            IsHighlighted = false;
    }

    private async Task DeleteMessage()
    {
        await CloseFlyoutAsync();

        if (!CanDelete)
            return;

        if (IsOutgoing)
        {
            CancelOutgoing?.Invoke();
            return;
        }

        _deleteCommand.Execute(Message).Subscribe();
    }

    private async Task ViewProfileAsync()
    {
        await CloseFlyoutAsync();

        OpenSenderProfile();
    }

    private async Task StartReplyAsync()
    {
        await CloseFlyoutAsync();

        if (CanReply)
            _replyCommand.Execute(Message).Subscribe();
    }

    private async Task StartEditAsync()
    {
        await CloseFlyoutAsync();

        _editCommand.Execute(Message).Subscribe();
    }

    private void OpenReply()
    {
        _jumpToMessageCommand.Execute(Reply!.MessageId).Subscribe();
    }
}
