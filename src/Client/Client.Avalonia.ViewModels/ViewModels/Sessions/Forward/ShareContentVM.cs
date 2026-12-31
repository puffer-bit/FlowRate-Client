using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Disposables;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Shared.Enums;
using Shared.Validation;

namespace Client.ViewModels.Sessions.Forward;

/// <summary>
/// The window that sends what another application shared. The comment goes in the same message, above the shared text.
/// The messages are handed to the outbox, which uploads the files and shows each message in its chat meanwhile.
/// </summary>
public sealed class ShareContentVM : ChatTargetsVM
{
    private readonly Func<ForwardTargets> _findTargets;
    private readonly Func<PickedFile, string, ChatAttachmentVM> _attach;
    private readonly Action<ChatOutgoingMessage> _enqueue;
    private readonly string? _text;
    private readonly IReadOnlyList<PickedFile> _files;

    public override string QuoteTitle { get; }
    public override string? QuoteText { get; }
    protected override string SendKey => "share.send";
    protected override string FailedKey => "share.failed";

    /// <param name="attach">Makes the attachment of a file for the chat with the given name; each message has its own.</param>
    public ShareContentVM(ICoordinatorSession session, SharedContent content, Func<ForwardTargets> findTargets,
        Func<PickedFile, string, ChatAttachmentVM> attach, Action<ChatOutgoingMessage> enqueue)
        : base(session, findTargets())
    {
        _findTargets = findTargets;
        _attach = attach;
        _enqueue = enqueue;
        _text = ChatTextContent.Normalize(content.Text) is { Length: > 0 } text ? text : null;
        _files = content.Files.Take(Limits.ChatAttachmentsMaxCount).ToList();

        var line = _text?.ReplaceLineEndings(" ");
        QuoteTitle = _files.Count switch
        {
            0 => Strings.Get("share.text"),
            1 => _files[0].Name,
            _ => Strings.Format("share.files", ("count", _files.Count))
        };
        QuoteText = line ?? (_files.Count switch
        {
            1 => SizeText.Format(_files[0].Size),
            _ => string.Join(", ", _files.Select(file => file.Name))
        });
        if (content.Files.Count > _files.Count)
            Error = Strings.Format("chat.attach.limit", ("limit", Limits.ChatAttachmentsMaxCount));

        // Right after the start the contacts may come later than the chats
        session.UserRelationsChanged += OnRelationsChanged;
        Disposables.Add(Disposable.Create(() => session.UserRelationsChanged -= OnRelationsChanged));
    }

    private void OnRelationsChanged() => Dispatcher.UIThread.Post(() =>
    {
        // A chat made by the sending itself changes them too
        if (IsDisposed || IsBusy || Sent.Count > 0)
            return;

        var picked = Targets.All.Where(target => target.IsPicked).ToList();
        var targets = _findTargets();
        foreach (var target in targets.All)
            target.IsPicked = picked.Any(old => old.ChatId == target.ChatId && old.ContactId == target.ContactId);
        Targets = targets;
        RefreshPicked();
    });

    protected override async Task<ErrorCode?> SendToAsync(ForwardTargetVM target)
    {
        if (await EnsureChatAsync(target) is { } error)
            return error;

        var comment = ChatTextContent.Normalize(Comment);
        var text = string.Join("\n", new[] { comment, _text }.Where(part => !string.IsNullOrEmpty(part)));
        if (text.Length > ChatTextContent.MaxLength)
        {
            // Together they are too long for one message
            Enqueue(target, comment, []);
            text = _text!;
        }

        Enqueue(target, text, _files);
        return null;
    }

    private void Enqueue(ForwardTargetVM target, string text, IReadOnlyList<PickedFile> files)
    {
        var user = Session.GetCurrentUser();
        _enqueue(new ChatOutgoingMessage(user.CoordinatorInstanceId, target.ChatId!.Value, user.Id,
            ChatTextContent.FromUserInput(text), null, null, false,
            files.Select(file => _attach(file, target.Name)).ToList(), target.Name));
    }
}
