using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Shared.Models.Media;

namespace Client.Application.Sessions.Hybrid;

/// <summary>On whose screens we may draw in one session, as their sharers and the server say. UI thread.</summary>
public sealed class ScreenDrawingAccess(int sessionId)
{
    private readonly HashSet<int> _allowing = [];
    private readonly HashSet<int> _forbidding = [];
    private readonly List<HybridSessionPeerEvent> _pending = [];
    private bool _hasSnapshot;

    /// <summary>The user shares a screen and lets the viewers draw on it.</summary>
    public bool IsAllowedBy(int sharerId) => _allowing.Contains(sharerId);

    /// <summary>The user forbade us alone to draw on their screen.</summary>
    public bool IsForbiddenBy(int sharerId) => _forbidding.Contains(sharerId);

    public void LoadSnapshot(IEnumerable<PeerModel> peers)
    {
        _allowing.Clear();
        _allowing.UnionWith(peers.Where(peer => peer.IsScreenDrawingAllowed).Select(peer => peer.UserId));
        _forbidding.Clear();

        _hasSnapshot = true;
        foreach (var change in _pending)
            Apply(change);
        _pending.Clear();
    }

    public void Apply(HybridSessionPeerEvent change)
    {
        if (change.SessionId != sessionId)
            return;

        if (!_hasSnapshot)
        {
            _pending.Add(change);
            return;
        }

        switch (change)
        {
            case PeerScreenDrawingChangedEvent drawing:
                Set(_allowing, drawing.UserId, drawing.IsAllowed);
                break;
            case PeerScreenDrawingForbiddenEvent forbidden:
                Set(_forbidding, forbidden.UserId, forbidden.IsForbidden);
                break;
            // A share that restarts goes on with the same rules
            case PeerTrackStoppedEvent { SourceType: MediaSourceType.Screen, IsRestarting: false }:
            case PeerLeftEvent:
                Forget(change.UserId);
                break;
            // Everyone is announced again after our rejoin, and a ban is told again when we start watching
            case PeerJoinedEvent joined:
                Forget(joined.UserId);
                Set(_allowing, joined.UserId, joined.Peer.IsScreenDrawingAllowed);
                break;
        }
    }

    private void Forget(int userId)
    {
        _allowing.Remove(userId);
        _forbidding.Remove(userId);
    }

    private static void Set(HashSet<int> users, int userId, bool isIn)
    {
        if (isIn)
            users.Add(userId);
        else
            users.Remove(userId);
    }
}
