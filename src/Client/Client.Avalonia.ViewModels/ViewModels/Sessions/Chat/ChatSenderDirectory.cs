using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Coordinator;
using Client.Avalonia.Localization;
using Client.Core.Chat;
using Client.Core.Coordinator;
using Client.Core.Users;
using Client.Services;
using Shared.Enums.User;

namespace Client.ViewModels.Sessions.Chat;

/// <summary>
/// The users a chat shows: messages carry only the author id, so names, avatars and statuses are
/// looked up and kept here, with the roles that color the names, together with the users mentioned in the texts.
/// Touched only on the UI thread.
/// </summary>
public sealed class ChatSenderDirectory : IDisposable
{
    private static string UnknownName => Strings.Get("chat.unknownUser");
    private static string DeletedName => Strings.Get("chat.deletedUser");
    // Shown for a mentioned user whose name is still being looked up
    private const string PendingMentionName = "…";

    private readonly Dictionary<int, string> _names = new();
    private readonly Dictionary<int, string> _displayNames = new();
    private readonly Dictionary<int, string?> _avatars = new();
    private readonly Dictionary<int, UserStatus> _statuses = new();
    // Online from a phone
    private readonly HashSet<int> _mobile = [];
    private readonly Dictionary<int, UserKind> _kinds = new();
    private readonly Dictionary<int, IReadOnlyList<int>> _roleIds = new();
    private readonly HashSet<int> _resolving = new();
    private readonly HashSet<int> _deleted = new();
    private readonly ICoordinatorSession _session;
    private readonly int _currentUserId;
    private readonly EventSubscriptions _subscriptions = new();

    /// <summary>
    /// Something shown of the users has changed; raised on the UI thread with the users it concerns,
    /// or null when it may concern any of them (roles, permissions).
    /// </summary>
    public event Action<IReadOnlyCollection<int>?>? Changed;

    public ChatSenderDirectory(ICoordinatorSession session, int currentUserId)
    {
        _session = session;
        _currentUserId = currentUserId;
        _subscriptions
            .Add(() => session.UserUpdated += OnUserUpdated, () => session.UserUpdated -= OnUserUpdated)
            .Add(() => session.UserDeleted += OnUserDeleted, () => session.UserDeleted -= OnUserDeleted)
            .Add(() => session.PermissionsChanged += OnPermissionsChanged,
                () => session.PermissionsChanged -= OnPermissionsChanged);
    }

    /// <summary>
    /// Looks up the users that are not known yet, all of them in one request.
    /// </summary>
    public async Task ResolveAsync(HashSet<int> userIds)
    {
        userIds.ExceptWith(_names.Keys);
        userIds.ExceptWith(_resolving);
        if (userIds.Count == 0)
            return;

        _resolving.UnionWith(userIds);
        try
        {
            var users = await _session.GetUsers(userIds);

            await UiThread.RunAsync(() =>
            {
                // Users missing from the result are not remembered, so the next page asks for them again
                foreach (var user in users.Values)
                    Remember(user);

                // A deleted user is remembered, so it is not asked for again
                foreach (var userId in userIds)
                {
                    if (!users.ContainsKey(userId) && _session.IsUserDeleted(userId))
                        MarkDeleted(userId);
                }

                Changed?.Invoke(userIds);
            });
        }
        finally
        {
            await UiThread.RunAsync(() => _resolving.ExceptWith(userIds));
        }
    }

    /// <summary>
    /// The users a message needs: its author, the first one of a forwarded message, the author of what it answers, and those mentioned in both.
    /// </summary>
    public static void CollectUserIds(ChatMessageVM message, HashSet<int> userIds)
    {
        if (message.Message.SenderUserId > 0) userIds.Add(message.Message.SenderUserId);
        if (message.Message.IsSystem && message.Message.SystemContent is { } content)
        {
            if (content.ActorUserId is > 0) userIds.Add(content.ActorUserId.Value);
            if (content.SubjectUserId is > 0) userIds.Add(content.SubjectUserId.Value);
        }
        foreach (var reaction in message.Message.Reactions)
            if (reaction.UserId > 0) userIds.Add(reaction.UserId);
        if (message.Message.ForwardedFromUserId is { } authorId)
            userIds.Add(authorId);
        if (message.Reply?.SenderUserId is { } replySenderId)
            userIds.Add(replySenderId);
        userIds.UnionWith(ChatMessageBody.UserIdsIn(message.Message.TextContent?.Text));
        userIds.UnionWith(ChatMessageBody.UserIdsIn(message.Reply?.SourceText));
    }

    // Raised on the socket thread. A name still being looked up comes from the updated cache anyway
    private void OnUserUpdated(UserModel user) => Dispatcher.UIThread.Post(() =>
    {
        if (!_names.TryGetValue(user.Id, out var name)
            || (name == user.Username && _displayNames.GetValueOrDefault(user.Id) == DisplayNameOf(user) && _avatars.GetValueOrDefault(user.Id) == user.AvatarUrl
                && _statuses.GetValueOrDefault(user.Id) == user.Status
                && _mobile.Contains(user.Id) == user.IsMobile
                && _kinds.GetValueOrDefault(user.Id) == user.Kind
                && _roleIds.GetValueOrDefault(user.Id, []).SequenceEqual(user.RoleIds)))
            return;

        Remember(user);
        // Any message may mention the user, not only theirs
        Changed?.Invoke([user.Id]);
    });

    // Raised on the socket thread
    private void OnUserDeleted(int userId) => Dispatcher.UIThread.Post(() =>
    {
        MarkDeleted(userId);
        Changed?.Invoke([userId]);
    });

    // Raised on the transport thread; the names, colors or order of the roles may have changed
    private void OnPermissionsChanged(CoordinatorPermissions permissions) =>
        Dispatcher.UIThread.Post(() => Changed?.Invoke(null));

    private void Remember(UserModel user)
    {
        _names[user.Id] = user.Username;
        _displayNames[user.Id] = DisplayNameOf(user);
        _avatars[user.Id] = user.AvatarUrl;
        _statuses[user.Id] = user.Status;
        if (user.IsMobile)
            _mobile.Add(user.Id);
        else
            _mobile.Remove(user.Id);
        _roleIds[user.Id] = user.RoleIds;
        _kinds[user.Id] = user.Kind;
    }

    private static string DisplayNameOf(UserModel user) =>
        string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName;

    private void MarkDeleted(int userId)
    {
        _deleted.Add(userId);
        _names[userId] = DeletedName;
        _displayNames.Remove(userId);
        _avatars.Remove(userId);
        _statuses.Remove(userId);
        _mobile.Remove(userId);
        _roleIds.Remove(userId);
        _kinds.Remove(userId);
    }

    /// <param name="changedUserIds">The users whose change is applied; null when any of them may have changed.</param>
    public void Apply(ChatMessageVM messageVm, IReadOnlyCollection<int>? changedUserIds = null)
    {
        var senderId = messageVm.Message.SenderUserId;
        messageVm.SenderName = GetName(senderId);
        messageVm.IsSenderDeleted = _deleted.Contains(senderId);
        messageVm.SenderAvatarUrl = _avatars.GetValueOrDefault(senderId);
        messageVm.SenderColor = GetColor(senderId);
        messageVm.SenderKind = _kinds.GetValueOrDefault(senderId);
        messageVm.OutranksSender = _session.Permissions.Outranks(_roleIds.GetValueOrDefault(senderId, []));
        if (messageVm.Message.ForwardedFromUserId is { } authorId)
        {
            messageVm.ForwardedFromName = GetName(authorId);
            messageVm.IsForwardedFromDeleted = _deleted.Contains(authorId);
        }
        messageVm.SystemParts = ChatSystemMessageText.Parts(messageVm.Message,
            id => _deleted.Contains(id) ? DeletedName : _displayNames.GetValueOrDefault(id) ?? GetName(id),
            id => _displayNames.ContainsKey(id) && !_deleted.Contains(id));
        messageVm.Body = messageVm.Message.TextContent is { } text ? RenderBody(text.Text) : null;
        messageVm.Reactions.ApplyUserNames(id => _deleted.Contains(id) ? DeletedName : GetName(id) ?? UnknownName, this,
            changedUserIds);

        if (messageVm.Reply != null)
            Apply(messageVm.Reply);
    }

    public void Apply(ChatReplyPreviewVM replyVm)
    {
        replyVm.SenderName = replyVm.SenderUserId is { } senderUserId ? GetName(senderUserId) : UnknownName;
        replyVm.IsSenderDeleted = replyVm.SenderUserId is { } userId && _deleted.Contains(userId);
        replyVm.SenderColor = replyVm.SenderUserId is { } colorUserId ? GetColor(colorUserId) : null;
        replyVm.RenderText(RenderText);
    }

    public ChatMessageBody RenderBody(string text) =>
        ChatMessageBody.Create(text, GetMentionName, _currentUserId, UnknownName);

    // Quotes are rendered again each time a name changes; a body that came out the same keeps its text
    private readonly Dictionary<ChatMessageBody, string> _renderedTexts = new();

    public string RenderText(string text)
    {
        var body = RenderBody(text);
        if (!_renderedTexts.TryGetValue(body, out var rendered))
        {
            rendered = ChatMarkdown.Render(body).Text;
            _renderedTexts[body] = rendered;
        }

        return rendered;
    }

    /// <summary>
    /// Whether a change of <paramref name="userIds"/> shows in the message: its author, the author of
    /// what it answers, the users of its system text and reactions, and those mentioned.
    /// </summary>
    public static bool Concerns(ChatMessageVM message, IReadOnlyCollection<int> userIds)
    {
        var shown = new HashSet<int>();
        CollectUserIds(message, shown);
        foreach (var userId in userIds)
        {
            if (shown.Contains(userId))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The name as it is known, or null.
    /// </summary>
    public string? FindName(int userId) => _names.GetValueOrDefault(userId);
    public string? FindAvatarUrl(int userId) => _avatars.GetValueOrDefault(userId);
    public UserStatus? FindStatus(int userId) => _statuses.TryGetValue(userId, out var status) ? status : null;

    /// <summary>The user is online from a phone, as far as is known.</summary>
    public bool IsMobile(int userId) => _mobile.Contains(userId);

    /// <summary>The user is a bot of either kind, as far as is known.</summary>
    public bool IsBot(int userId) => _kinds.GetValueOrDefault(userId).IsBot();

    /// <summary>
    /// The color of the highest role of the user that has one, 0xRRGGBB; null when none of them has.
    /// </summary>
    private int? GetColor(int userId)
    {
        if (!_roleIds.TryGetValue(userId, out var roleIds))
            return null;

        // The roles are ordered from the lowest
        return _session.Permissions.Roles
            .LastOrDefault(role => role.Color != null && roleIds.Contains(role.Id))?.Color;
    }

    private string? GetMentionName(int userId) =>
        _names.TryGetValue(userId, out var name) ? name
        : _resolving.Contains(userId) ? PendingMentionName
        : null;

    // Null while the name is still being looked up, so nothing flashes as unknown in the meantime
    private string? GetName(int userId)
    {
        if (_names.TryGetValue(userId, out var name))
            return name;

        return _resolving.Contains(userId) ? null : UnknownName;
    }

    public void Dispose() => _subscriptions.Dispose();
}
