using System.Collections.Immutable;
using Client.Application.Ports;
using Client.Core.Coordinator;
using Client.Core.Users;
using Shared.Enums;
using Shared.Protocol;

namespace Client.Application.Coordinator;

/// <summary>The contacts and the blocked users of the current user, as the server keeps them.</summary>
public sealed partial class CoordinatorSession
{
    // Replaced whole under the lock, read from any thread
    private readonly Lock _relationsLock = new();
    private ImmutableDictionary<int, UserRelation> _relations = ImmutableDictionary<int, UserRelation>.Empty;

    public event Action? UserRelationsChanged;

    public bool HasUserRelations =>
        CoordinatorModel?.Features.Contains(ServerFeatures.UserRelations) == true && _currentUser?.IsBot != true;

    public IReadOnlyCollection<UserRelation> UserRelations => _relations.Values.ToList();

    public bool IsContact(int userId) => _relations.TryGetValue(userId, out var relation) && relation.IsContact;

    public bool IsBlocked(int userId) => _relations.TryGetValue(userId, out var relation) && relation.IsBlocked;

    public Task<RequestResult> SetContact(int userId, bool isContact) =>
        SetRelationAsync(() => _gateway.SetContact(userId, isContact));

    public Task<RequestResult> SetBlocked(int userId, bool isBlocked) =>
        SetRelationAsync(() => _gateway.SetBlocked(userId, isBlocked));

    private async Task<RequestResult> SetRelationAsync(Func<Task<UserRelation>> send)
    {
        if (!HasUserRelations)
            return ErrorCode.FeatureDisabled;

        var response = await SendAsync(send);
        // The notification about the same change may come before the answer or after it
        if (response.Value is { } relation)
            ApplyRelation(relation);
        return response.Result;
    }

    /// <summary>
    /// Loads the relations on login, before anything is shown. When the server refuses, those of the previous
    /// connection stay: a blocked user must not come back because of a failed request.
    /// </summary>
    private async Task LoadRelationsAsync(CoordinatorSessionModel coordinator, UserModel user,
        CancellationToken cancellationToken)
    {
        if (user.IsBot || !coordinator.Features.Contains(ServerFeatures.UserRelations))
        {
            lock (_relationsLock) _relations = _relations.Clear();
            return;
        }

        try
        {
            var relations = await _gateway.GetUserRelations().WaitAsync(cancellationToken);
            lock (_relationsLock) _relations = relations.ToImmutableDictionary(relation => relation.User.Id);
        }
        catch (RequestFailedException exception)
        {
            LogRelationsNotLoaded(LogName, exception.Code);
        }
    }

    private void ApplyRelation(UserRelation relation)
    {
        lock (_relationsLock)
        {
            var known = _relations.GetValueOrDefault(relation.User.Id);
            _relations = relation.IsEmpty
                ? _relations.Remove(relation.User.Id)
                : _relations.SetItem(relation.User.Id, relation);
            if (known?.IsContact == relation.IsContact && known.IsBlocked == relation.IsBlocked)
                return;
            if (known == null && relation.IsEmpty)
                return;
        }

        UserRelationsChanged?.Invoke();
    }

    /// <summary>The user kept in a relation follows their name, avatar and status.</summary>
    private void UpdateRelatedUser(UserModel user)
    {
        lock (_relationsLock)
            if (_relations.TryGetValue(user.Id, out var relation))
                _relations = _relations.SetItem(user.Id, relation with { User = user });
    }

    private void ForgetRelation(int userId)
    {
        lock (_relationsLock)
        {
            if (!_relations.ContainsKey(userId))
                return;
            _relations = _relations.Remove(userId);
        }

        UserRelationsChanged?.Invoke();
    }
}
