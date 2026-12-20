using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;
using Client.Core.Sessions.Hybrid;
using Client.ViewModels.Sessions.Hybrid.Events;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridMyCameraVM :
    IEventHandler<SessionJoinedEvent>, IEventHandler<SessionStateChangedEvent>,
    IEventHandler<MediaAppliedEvent>, IEventHandler<MediaFailedEvent>,
    IEventHandler<SessionErrorEvent>
{
    public async ValueTask HandleAsync(SessionJoinedEvent evt, CancellationToken ct)
    {
        if (_preferences == null || _context.IsClosed)
            return;

        var preferences = await _preferences.GetAsync();
        if (!_context.IsClosed)
            _gate.NoteLastBroadcast(preferences.LastWasCamera);
    }

    public ValueTask HandleAsync(SessionStateChangedEvent evt, CancellationToken ct)
    {
        // The connection brings the camera back on the next transport, and MediaAppliedEvent turns the button on again
        if (evt.State is HybridSessionState.Failed or HybridSessionState.Disconnected or HybridSessionState.Reconnecting
            or HybridSessionState.WaitingForSfuNode)
            IsOn = false;
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(MediaAppliedEvent evt, CancellationToken ct)
    {
        IsOn = _input != null && _session.IsCameraStarted;
        return ValueTask.CompletedTask;
    }

    // Given up for good, otherwise the user would see it come back by itself after the next reconnect
    public async ValueTask HandleAsync(MediaFailedEvent evt, CancellationToken ct)
    {
        if (evt.Kind != HybridMediaKind.Camera)
            return;

        Forget();
        await _connection.StopCameraAsync();

        if (!evt.Result.IsRejected)
            _popUps.ShowBroadcastError(Strings.Format("camera.startFailed", ("reason", evt.Details ?? evt.Result.ToString())));
    }

    // The error itself is shown by HybridLifecycleVM
    public ValueTask HandleAsync(SessionErrorEvent evt, CancellationToken ct)
    {
        if (evt.Error.Kind == HybridSessionErrorKind.CameraCaptureFailed)
            Forget();
        return ValueTask.CompletedTask;
    }
}
