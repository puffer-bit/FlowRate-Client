using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Events;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.ViewModels.Sessions.Hybrid.Events;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

// The session events this part reacts to. They arrive on the UI thread, in the order set by ActiveHybridSessionVM
public sealed partial class HybridMyScreenVM :
    IEventHandler<SessionStateChangedEvent>, IEventHandler<MediaAppliedEvent>,
    IEventHandler<MediaFailedEvent>, IEventHandler<SessionErrorEvent>,
    IEventHandler<ScreenCastClosedEvent>, IEventHandler<PerfSampledEvent>
{
    public ValueTask HandleAsync(SessionStateChangedEvent evt, CancellationToken ct)
    {
        // The connection brings the share back on the next transport, and MediaAppliedEvent turns the button on again
        if (evt.State is HybridSessionState.Failed or HybridSessionState.Disconnected or HybridSessionState.Reconnecting
            or HybridSessionState.WaitingForSfuNode)
            IsOn = false;
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleAsync(MediaAppliedEvent evt, CancellationToken ct)
    {
        IsOn = _input != null && _session.IsScreenShareStarted;
        return ValueTask.CompletedTask;
    }

    // Whatever failed is given up for good, otherwise the user would see it come back by itself after the next reconnect
    public async ValueTask HandleAsync(MediaFailedEvent evt, CancellationToken ct)
    {
        if (evt.Kind == HybridMediaKind.Screen)
            await OnFailedAsync(evt.Result, evt.Details);
    }

    // The session has already stopped the share; all that's left is giving the source back to the system.
    // The error itself is shown by HybridLifecycleVM
    public async ValueTask HandleAsync(SessionErrorEvent evt, CancellationToken ct)
    {
        if (evt.Error.Kind == HybridSessionErrorKind.ScreenCaptureFailed && _input != null)
            await StopAsync();
    }

    public async ValueTask HandleAsync(ScreenCastClosedEvent evt, CancellationToken ct)
    {
        // A source picked in the dialog but not started yet is gone too
        _sourceSelect?.DropSystemInput();

        if (_input != null)
            await StopAsync();
    }

    public ValueTask HandleAsync(PerfSampledEvent evt, CancellationToken ct)
    {
        if (_settings is { } settings)
            _encoderRuns?.Add(evt.Report, settings);
        return ValueTask.CompletedTask;
    }
}
