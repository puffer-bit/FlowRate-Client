using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.ViewModels.Sessions.Hybrid.Events;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The screen and the camera of a blocked user get no tile. Who sends them is still remembered, so the tiles are back
/// once the user is unblocked.
/// </summary>
public sealed partial class HybridWatchVM : IEventHandler<UserRelationsChangedEvent>
{
    // Everyone who sends a screen or a camera, blocked or not. UI thread only
    private readonly HashSet<int> _sharedScreens = [];
    private readonly HashSet<int> _activeCameras = [];

    public ValueTask HandleAsync(UserRelationsChangedEvent evt, CancellationToken ct)
    {
        if (_context.IsClosed)
            return ValueTask.CompletedTask;

        foreach (var userId in _sharedScreens.ToArray())
        {
            if (!_peers.IsBlocked(userId))
            {
                AddScreenStream(userId);
                continue;
            }

            ForgetScreenRestart(userId);
            RemoveScreenStream(userId);
            _sharedScreens.Add(userId);
        }

        foreach (var userId in _activeCameras.ToArray())
        {
            if (!_peers.IsBlocked(userId))
            {
                ApplyCameraChanged(userId, true);
                continue;
            }

            RemoveCameraStream(userId);
            _activeCameras.Add(userId);
        }

        return ValueTask.CompletedTask;
    }
}
