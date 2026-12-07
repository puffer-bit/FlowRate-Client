using Client.Application.Coordinator;
using Client.Application.Ports.Repositories;
using Client.Core.Chat;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Client.Application.Chat;

/// <summary>
/// The unread counts of the chats of the attached coordinator, as the server keeps them: the server counts,
/// this only holds the last state it sent, from <see cref="ICoordinatorSession.RequestChatReadStates"/> on
/// attaching and from <see cref="ICoordinatorSession.ChatReadStateChanged"/> after that. Deleted messages and
/// edits that take a mention away lower the counts there, and every device of the user sees the same.
/// <see cref="MarkRead"/> clears a chat at once, before the server confirms; telling the server is the job of
/// <see cref="ChatReceipts.ReportRead"/>. A state from the server with a position behind the one marked here
/// is older than the mark and is dropped: the answer to the mark brings the right counts.
/// The positions this device once kept itself are handed to the server on the first attach and removed.
/// Events are raised outside the lock, on any thread.
/// </summary>
public sealed class ChatReadTracker(IChatReadStateRepository? legacyRepository = null,
    ILogger<ChatReadTracker>? logger = null)
{
    private readonly object _lock = new();
    private readonly Dictionary<int, ChatReadState> _states = new();
    private readonly ILogger _logger = logger ?? NullLogger<ChatReadTracker>.Instance;
    private ICoordinatorSession? _session;
    private int _generation;

    public event Action<ChatReadState>? StateChanged;

    public async Task AttachAsync(ICoordinatorSession session)
    {
        Detach();
        int generation;
        lock (_lock)
        {
            _session = session;
            generation = _generation;
        }
        session.ChatReadStateChanged += OnServerState;

        // Before the first request of the states: the server starts a chat without a position at its last
        // message, which would hide what this device still had unread
        await HandOverLegacyAsync(session).ConfigureAwait(false);

        var states = await session.RequestChatReadStates().ConfigureAwait(false);
        if (!states.IsSuccess)
        {
            _logger.LogWarning("Loading the unread counts failed: {Result}", states.Error);
            return;
        }

        List<ChatReadState> changed = [];
        lock (_lock)
        {
            if (generation != _generation)
                return;
            foreach (var state in states.Value)
            {
                // A live state may have come before the answer
                if (_states.TryGetValue(state.ChatId, out var known)
                    && known.LastReadMessageId > state.LastReadMessageId)
                    continue;
                _states[state.ChatId] = state;
                changed.Add(state);
            }
        }
        foreach (var state in changed)
            StateChanged?.Invoke(state);
    }

    public void Detach()
    {
        ICoordinatorSession? session;
        lock (_lock)
        {
            session = _session;
            _session = null;
            _generation++;
            _states.Clear();
        }
        if (session != null)
            session.ChatReadStateChanged -= OnServerState;
    }

    public ChatReadState? Get(int chatId)
    {
        lock (_lock)
            return _states.GetValueOrDefault(chatId);
    }

    /// <summary>
    /// The chat is read up to <paramref name="messageId"/>, the newest message the user has: its counts go to
    /// zero here at once. The server is told by <see cref="ChatReceipts.ReportRead"/>.
    /// </summary>
    public void MarkRead(int chatId, int messageId)
    {
        ChatReadState updated;
        lock (_lock)
        {
            if (_session == null)
                return;
            var state = _states.GetValueOrDefault(chatId) ?? new ChatReadState(chatId, 0, 0, 0);
            updated = state with
            {
                LastReadMessageId = Math.Max(messageId, state.LastReadMessageId), UnreadCount = 0, MentionCount = 0
            };
            // Repeating a read position must not feed StateChanged back into the UI indefinitely
            if (updated == state)
                return;
            _states[chatId] = updated;
        }
        StateChanged?.Invoke(updated);
    }

    private void OnServerState(ChatReadState state)
    {
        lock (_lock)
        {
            if (_session == null)
                return;
            if (_states.TryGetValue(state.ChatId, out var known)
                && (known.LastReadMessageId > state.LastReadMessageId || known == state))
                return;
            _states[state.ChatId] = state;
        }
        StateChanged?.Invoke(state);
    }

    private async Task HandOverLegacyAsync(ICoordinatorSession session)
    {
        if (legacyRepository == null)
            return;
        var user = session.GetCurrentUser();
        try
        {
            var positions = await legacyRepository.GetAsync(user.CoordinatorInstanceId, user.Id)
                .ConfigureAwait(false);
            foreach (var position in positions.Where(position => position.LastReadMessageId > 0))
            {
                var result = await session.MarkChatRead(position.ChatId, position.LastReadMessageId)
                    .ConfigureAwait(false);
                // Not connected any more: tried again on the next attach
                if (!result.IsSuccess && result.Error == Shared.Enums.ErrorCode.NotConnected)
                    return;
            }
            await legacyRepository.DeleteAsync(user.CoordinatorInstanceId, user.Id).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Handing the local read positions over to the server failed");
        }
    }
}
