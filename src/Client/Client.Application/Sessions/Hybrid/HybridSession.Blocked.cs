using Client.Core.Users;
using Shared.Models.Media;

namespace Client.Application.Sessions.Hybrid;

/// <summary>
/// Users blocked by the current one stay in the session, as others talk to them, but nothing of theirs is played or
/// watched here: their voice and the sound of their screen are silent, their screen and camera are not received.
/// </summary>
public sealed partial class HybridSession
{
    // The relations known when they last changed, to bring back the sound of those unblocked since
    private HashSet<int> _blockedUsers = [];
    private readonly Lock _blockedUsersLock = new();

    private bool IsUserBlocked(int userId) => _coordinatorSession.IsBlocked(userId);

    private HashSet<int> GetBlockedUsers() => _coordinatorSession.UserRelations.Where(relation => relation.IsBlocked)
        .Select(relation => relation.User.Id).ToHashSet();

    // Raised on any thread
    private void OnUserRelationsChanged()
    {
        if (IsDisposed)
            return;

        var blocked = GetBlockedUsers();
        List<int> changed;
        lock (_blockedUsersLock)
        {
            // Those blocked before the session was opened are silent since their tracks started, so it does no harm
            // to apply them again
            changed = _blockedUsers.Union(blocked).ToList();
            _blockedUsers = blocked;
        }

        foreach (var userId in changed.Where(id => id != _coordinatorSession.GetCurrentUser().Id))
        {
            _webRTCService.SetInboundVolume(userId, MediaSourceType.Microphone, GetVolume(userId, PeerAudioChannel.Voice));
            _webRTCService.SetInboundVolume(userId, MediaSourceType.Screen, GetVolume(userId, PeerAudioChannel.Screen));

            lock (_speakingLock)
            {
                if (_speakingUsers.Contains(userId))
                    PublishSpeaking(userId);
            }

            if (blocked.Contains(userId) && IsWatchingScreen(userId))
                _ = SetScreenWatchAsync(userId, false);
            RequestCamera(userId);
        }
    }
}
