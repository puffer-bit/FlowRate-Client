using System.Collections.Concurrent;
using Client.Application.Ports;
using Client.Core.Media;
using Shared.Models.Media;

namespace Client.Application.Sessions.Hybrid;

public sealed partial class HybridSession
{
    // The videos of others nobody sees; made in the constructor, as it reaches the transport
    private readonly HiddenVideoPauses _videoPauses;

    // Whether our own screen and camera are seen; a preview nobody sees is not made. Not told is seen
    private readonly ConcurrentDictionary<MediaSourceType, bool> _ownVideoShown = new();

    public void SetVideoShown(int userId, MediaSourceType sourceType, bool isShown)
    {
        if (IsDisposed)
            return;

        if (userId != _coordinatorSession.GetCurrentUser().Id)
        {
            _videoPauses.SetShown(userId, sourceType, isShown);
            return;
        }

        if (_ownVideoShown.TryGetValue(sourceType, out var previous) && previous == isShown)
            return;

        _ownVideoShown[sourceType] = isShown;

        switch (sourceType)
        {
            case MediaSourceType.Screen when _screenOutbound is { } screen:
                _webRTCService.SetOutboundPreviewShown(screen.Id, IsScreenPreviewWanted(screen.UserId));
                break;
            case MediaSourceType.Camera when _cameraOutbound is { } camera:
                _webRTCService.SetOutboundPreviewShown(camera.Id, IsCameraPreviewWanted(camera.UserId));
                break;
        }
    }

    public void SetHiddenVideoDecodeStop(TimeSpan? delay) => _videoPauses.DecodeStopDelay = delay;

    private bool IsOwnVideoShown(MediaSourceType sourceType) => _ownVideoShown.GetValueOrDefault(sourceType, true);

    // Our own screen is watched as its preview, which costs a download of every frame
    private bool IsScreenPreviewWanted(int userId) => IsWatchingScreen(userId) && IsOwnVideoShown(MediaSourceType.Screen);

    private bool IsCameraPreviewWanted(int userId) => IsWatchingCamera(userId) && IsOwnVideoShown(MediaSourceType.Camera);

    // Under the lock of the pauses, so the transport learns them in the order they happen
    private void ApplyVideoPause(int userId, MediaSourceType sourceType, VideoPause pause) =>
        _webRTCService.SetInboundVideoPause(userId, sourceType, pause);

    // A transport made anew knows nothing of the videos paused on the previous one. Told after it became the
    // current one: a change meanwhile reaches it directly, and the list told here is no older than that
    private void ReplayVideoPauses(IWebRTCTransport transport)
    {
        foreach (var (userId, sourceType, pause) in _videoPauses.Snapshot())
            transport.SetInboundVideoPause(userId, sourceType, pause);
    }
}
