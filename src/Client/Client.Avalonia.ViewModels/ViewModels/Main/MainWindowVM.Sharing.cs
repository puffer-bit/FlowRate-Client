using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.Services;
using Client.ViewModels.Sessions.Chat;
using Client.ViewModels.Sessions.Forward;
using Client.ViewModels.Sessions.List;
using Microsoft.Extensions.Logging;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Main;

// What other applications share with this one
public sealed partial class MainWindowVM
{
    private ShareContentVM? _share;
    private bool _isListeningForShares;

    public Interaction<ShareContentVM, RxVoid> ShowShareWindow { get; } = new();

    /// <summary>Called once the start is over. Shared content waits for the chats, however late they come.</summary>
    private void ListenForShares()
    {
        if (_isListeningForShares)
            return;

        _isListeningForShares = true;
        IncomingShares.Received += () => Dispatcher.UIThread.Post(() => OnShared(isNew: true));
        SessionsList.WatchProperty(nameof(SessionsListVM.State), list => list.State)
            .Skip(1).Subscribe(_ => Dispatcher.UIThread.Post(() => OnShared(isNew: false)));
        OnShared(isNew: true);
    }

    private void OnShared(bool isNew)
    {
        if (!IncomingShares.HasPending)
            return;

        if (SessionsList.State == SessionsListState.Loaded)
            _ = ShareAsync();
        else if (isNew && SessionsList.State is (SessionsListState.Offline or SessionsListState.Failed))
            _notifications.Show(NotificationType.Info, Strings.Get("share.notConnected"));
    }

    private async Task ShareAsync()
    {
        // The newest content takes the place of the one chats are being chosen for; one being sent goes first
        if (_share is { } open)
        {
            if (!open.IsBusy)
                await open.CloseCommand.Execute();
            return;
        }

        while (_coordinatorSession is { } session && _chatServices.Outbox is { } outbox && IncomingShares.Take() is { } content)
        {
            try
            {
                if (content.IsEmpty)
                {
                    _notifications.Show(NotificationType.Error, Strings.Get("share.unreadable"));
                    continue;
                }

                if (ChatTextContent.Normalize(content.Text).Length is var length && length > ChatTextContent.MaxLength)
                {
                    _notifications.Show(NotificationType.Error, Strings.Format("chat.send.tooLong",
                        ("length", length), ("limit", ChatTextContent.MaxLength)));
                    continue;
                }

                if (content.Files.Count > 0 && _chatServices.AttachmentOptions is { } options)
                    await options.LoadAsync();

                using var vm = new ShareContentVM(session, content,
                    () => ForwardTargets.Find(session, content.Files.Count > 0, SessionsList.PrivateChats, SessionsList.Channels),
                    (file, chatName) => ChatComposerVM.CreateAttachment(file, _chatServices.Images,
                        _chatServices.AttachmentOptions, session.CoordinatorModel, _chatServices.Tasks, chatName),
                    message => outbox.Enqueue(session, message));
                _share = vm;
                try
                {
                    await ShowShareWindow.Handle(vm);
                }
                finally
                {
                    _share = null;
                }

                if (vm.Sent.Count > 1)
                    _notifications.Show(NotificationType.Success, Strings.Format("share.sent.many", ("count", vm.Sent.Count)));
                else if (vm.Sent.Count == 1 && _coordinatorSession == session)
                    await OpenTargetAsync(session, vm.Sent[0]);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Could not take what another application shared");
            }
        }
    }

    // Sent to one chat, the message is watched there while its files go
    private async Task OpenTargetAsync(ICoordinatorSession session, ForwardTargetVM target)
    {
        if (target.ContactId is { } userId)
        {
            if (session.UserRelations.FirstOrDefault(relation => relation.User.Id == userId)?.User is { } user)
                await OpenDirectChatAsync(user, call: false);
            return;
        }

        if (SessionsList.Sessions.OfType<ChatSessionVM>().FirstOrDefault(chat => chat.Model.Id == target.ChatId) is { } row)
            await OpenSession(row.Model);
    }
}
