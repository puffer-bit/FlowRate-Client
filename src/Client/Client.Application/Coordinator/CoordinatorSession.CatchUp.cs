using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Sessions;
using Microsoft.Extensions.Logging;
using Shared.Validation;

namespace Client.Application.Coordinator;

/// <summary>
/// Catching up on the chats after a reconnect, for a host with no chat views to sync themselves: what changed while
/// the connection was away comes through the same events as what changes live.
/// </summary>
public sealed partial class CoordinatorSession
{
    // Pages of changes one chat may bring after a reconnect; past them it starts again from where it is now
    private const int MaxCatchUpPages = 10;

    private readonly Lock _chatMarksLock = new();
    private readonly Dictionary<int, ChatMark> _chatMarks = new();
    private int _isCatchingUp;

    /// <summary>
    /// After every reconnect, raises <see cref="TextMessageAdded"/>, <see cref="TextMessageEdited"/> and
    /// <see cref="TextMessageDeleted"/> for what changed in the chats while the connection was away, as if it had
    /// come live. The first login only notes where each chat is: history before it is not raised. A chat that
    /// appeared while away starts from where it is at the reconnect. Off by default: the desktop client syncs its
    /// open chats itself; a host turns it on.
    /// </summary>
    public bool CatchesUpMissedMessages { get; set; }

    /// <summary>Catching up on the chats, or noting where they are after the first login.</summary>
    internal bool IsCatchingUp => Volatile.Read(ref _isCatchingUp) == 1;

    /// <summary>What was seen last of a chat: its revision and its newest message.</summary>
    private sealed class ChatMark
    {
        public long Revision;
        public int NewestMessageId;

        // What came live while the chat catches up, so that it is not raised twice
        public HashSet<(int MessageId, long Revision)>? Live;
    }

    private void NoteChatChange(int chatId, int messageId, long revision)
    {
        if (!CatchesUpMissedMessages)
            return;

        lock (_chatMarksLock)
        {
            if (!_chatMarks.TryGetValue(chatId, out var mark))
                _chatMarks[chatId] = mark = new ChatMark();

            mark.Revision = Math.Max(mark.Revision, revision);
            mark.NewestMessageId = Math.Max(mark.NewestMessageId, messageId);
            mark.Live?.Add((messageId, revision));
        }
    }

    private void OnConnectedForCatchUp()
    {
        if (CatchesUpMissedMessages && Interlocked.Exchange(ref _isCatchingUp, 1) == 0)
            _ = Task.Run(CatchUpAsync);
    }

    private async Task CatchUpAsync()
    {
        try
        {
            var (result, sessions) = await GetAllSessions();
            if (!result.IsSuccess)
                return;

            var chatIds = sessions.Sessions.Values.OfType<ChatSessionModel>().Select(chat => chat.Id).ToList();
            foreach (var chatId in chatIds)
            {
                if (ConnectionStatus != CoordinatorState.Connected)
                    return;

                ChatMark? mark;
                lock (_chatMarksLock)
                    _chatMarks.TryGetValue(chatId, out mark);

                if (mark == null)
                    await MarkChatAsync(chatId);
                else
                    await CatchUpChatAsync(chatId, mark);
            }

            // Chats that went away, or are no longer seen
            lock (_chatMarksLock)
                foreach (var chatId in _chatMarks.Keys.Except(chatIds).ToList())
                    _chatMarks.Remove(chatId);
        }
        catch (Exception exception)
        {
            LogCatchUpFailed(exception, LogName);
        }
        finally
        {
            Volatile.Write(ref _isCatchingUp, 0);
        }
    }

    /// <summary>Notes where a chat is now, without raising anything.</summary>
    private async Task MarkChatAsync(int chatId)
    {
        var (result, page) = await RequestChatHistoryPage(chatId, null, 1);
        if (!result.IsSuccess || page == null)
            return;

        lock (_chatMarksLock)
        {
            if (!_chatMarks.TryGetValue(chatId, out var mark))
                _chatMarks[chatId] = mark = new ChatMark();

            mark.Revision = Math.Max(mark.Revision, page.Revision);
            if (page.Messages.Count > 0)
                mark.NewestMessageId = Math.Max(mark.NewestMessageId, page.Messages.Max(message => message.Id));
        }
    }

    private async Task CatchUpChatAsync(int chatId, ChatMark mark)
    {
        long from;
        lock (_chatMarksLock)
        {
            from = mark.Revision;
            mark.Live = [];
        }

        try
        {
            for (var page = 0; page < MaxCatchUpPages; page++)
            {
                var (result, changes) = await RequestChatChanges(chatId, from, Limits.ChatHistoryMaxTake);
                if (!result.IsSuccess || changes == null)
                    return;

                if (changes.Reset)
                {
                    LogCatchUpReset(LogName, chatId);
                    lock (_chatMarksLock)
                        mark.Revision = Math.Max(mark.Revision, changes.Revision);
                    return;
                }

                foreach (var message in changes.Messages)
                    RaiseCaughtUp(chatId, mark, message);

                from = changes.Messages.Count > 0
                    ? Math.Max(from, changes.Messages.Max(message => message.Revision))
                    : changes.Revision;

                if (!changes.HasMore)
                {
                    lock (_chatMarksLock)
                        mark.Revision = Math.Max(mark.Revision, changes.Revision);
                    return;
                }
            }

            // More than the pages allow: the rest is left, and the chat goes on from where it is now
            LogCatchUpReset(LogName, chatId);
            await MarkChatAsync(chatId);
        }
        finally
        {
            lock (_chatMarksLock)
                mark.Live = null;
        }
    }

    private void RaiseCaughtUp(int chatId, ChatMark mark, ChatMessageModel message)
    {
        bool isLive, isNew;
        lock (_chatMarksLock)
        {
            isLive = mark.Live?.Contains((message.Id, message.Revision)) == true;
            isNew = message.Id > mark.NewestMessageId;
            mark.NewestMessageId = Math.Max(mark.NewestMessageId, message.Id);
            mark.Revision = Math.Max(mark.Revision, message.Revision);
        }

        if (isLive)
            return;

        if (message.IsDeleted)
        {
            RaiseEach(TextMessageDeleted, nameof(TextMessageDeleted),
                handler => handler(chatId, message.Id, message.Revision));
            return;
        }

        message.IsMine = message.SenderUserId == GetCurrentUser().Id;
        if (isNew)
            RaiseEach(TextMessageAdded, nameof(TextMessageAdded),
                handler => handler(chatId, message));
        else
            RaiseEach(TextMessageEdited, nameof(TextMessageEdited),
                handler => handler(chatId, message));
    }

    [LoggerMessage(LogLevel.Warning, "[{Coordinator}] Catching up on the chats after a reconnect failed")]
    private partial void LogCatchUpFailed(Exception exception, string coordinator);

    [LoggerMessage(LogLevel.Warning,
        "[{Coordinator}] Chat {ChatId} changed too much while away to catch up; it goes on from where it is now")]
    private partial void LogCatchUpReset(string coordinator, int chatId);
}
