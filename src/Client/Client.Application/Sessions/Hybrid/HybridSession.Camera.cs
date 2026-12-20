using System.Collections.Concurrent;
using Shared.Models.Media;
using Client.Application.Ports;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Core.Sessions.Hybrid;
using Shared.Enums;
using Microsoft.Extensions.Logging;

namespace Client.Application.Sessions.Hybrid;

public sealed partial class HybridSession
{
    private OutboundTrack? _cameraOutbound;
    private readonly SemaphoreSlim _cameraChange = new(1, 1);
    private readonly ConcurrentDictionary<int, bool> _cameraUsers = new();
    public bool IsCameraStarted => _cameraOutbound != null;
    public IReadOnlyCollection<int> CameraUsers => _cameraUsers.Keys.ToArray();
    public event Action<int, bool>? CameraChanged;

    public async Task<RequestResult> StartCameraAsync(VideoInput input, ScreenShareSettings settings)
    {
        await _cameraChange.WaitAsync();
        try { return await StartCameraCoreAsync(input, settings); }
        finally { _cameraChange.Release(); }
    }

    private async Task<RequestResult> StartCameraCoreAsync(VideoInput input, ScreenShareSettings settings)
    {
        if (IsDisposed) return ErrorCode.Internal;
        if (IsCameraStarted)
            return RequestResult.Success;
        var transport = _webRTCService;
        RequestResult result;
        OutboundTrack? outbound;
        try
        {
            (result, outbound) = await StartOutboundAsync(transport,
                new VideoOutboundStart(MediaSourceType.Camera, SendCodecOf(MediaSourceType.Camera, input, settings), input,
                    ForStart(MediaSourceType.Camera, input, settings, VideoSettings.Current.ForCamera()) with
                    { IsAudioEnabled = false, AudioAppKey = null }),
                offer => _coordinatorSession.StartVideoShareInHybridSession(Model.Id,
                    offer with { Settings = StreamSettingsOf(MediaSourceType.Camera, input, settings) }),
                () => _coordinatorSession.StopVideoShareInHybridSession(Model.Id));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Camera capture could not start in session {SessionId}", Model.Id);
            return ErrorCode.UnsupportedMedia;
        }
        if (outbound == null)
            return result;
        lock (_reconnectLock)
        {
            if (transport == _webRTCService && !IsDisposed)
            {
                _cameraOutbound = outbound;
                SetVideoStream(outbound.UserId, MediaSourceType.Camera, outbound.ToStreamInfo());
                SetCameraActive(outbound.UserId, true);
                transport.SetOutboundPreviewShown(outbound.Id, IsCameraPreviewWanted(outbound.UserId));
                return RequestResult.Success;
            }
        }
        transport.StopOutbound(outbound.Id);
        await _coordinatorSession.StopVideoShareInHybridSession(Model.Id);
        return ErrorCode.Internal;
    }

    public async Task<RequestResult> StopCameraAsync()
    {
        await _cameraChange.WaitAsync();
        try { return await StopCameraCoreAsync(); }
        finally { _cameraChange.Release(); }
    }

    private async Task<RequestResult> StopCameraCoreAsync()
    {
        var outbound = Interlocked.Exchange(ref _cameraOutbound, null);
        if (outbound == null)
            return RequestResult.Success;
        _webRTCService.StopOutbound(outbound.Id);
        SetCameraActive(outbound.UserId, false);
        return await _coordinatorSession.StopVideoShareInHybridSession(Model.Id);
    }

    public async Task<RequestResult> SwitchCameraAsync(VideoInput input, ScreenShareSettings settings)
    {
        await _cameraChange.WaitAsync();
        try
        {
            if (IsDisposed || _cameraOutbound is not { } outbound) return ErrorCode.Internal;
            var transport = _webRTCService;
            if (await Task.Run(() => transport.SwitchOutboundInput(outbound.Id, input)))
                return RequestResult.Success;
            await StopCameraCoreAsync();
            return await StartCameraCoreAsync(input, settings);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Camera could not be switched in session {SessionId}", Model.Id);
            return ErrorCode.UnsupportedMedia;
        }
        finally { _cameraChange.Release(); }
    }

    private async Task HandleCameraCaptureFailedAsync(IWebRTCTransport transport, string outboundId, string? reason)
    {
        await _cameraChange.WaitAsync();
        try
        {
            if (IsDisposed || transport != _webRTCService || _cameraOutbound?.Id != outboundId) return;
            await StopCameraCoreAsync();
            ErrorOccurred?.Invoke(new HybridSessionError(HybridSessionErrorKind.CameraCaptureFailed, reason));
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to stop camera in session {SessionId}", Model.Id);
        }
        finally { _cameraChange.Release(); }
    }

    public bool IsWatchingCamera(int userId) => _cameraUsers.TryGetValue(userId, out var watched) && watched;

    public void SetCameraWatch(int userId, bool isWatching)
    {
        if (!_cameraUsers.TryGetValue(userId, out var previous) ||
            !_cameraUsers.TryUpdate(userId, isWatching, previous))
            return;
        if (_cameraOutbound is { } outbound && outbound.UserId == userId)
            _webRTCService.SetOutboundPreviewShown(outbound.Id, IsCameraPreviewWanted(userId));
        _screenWatch?.SetCamera(Model.Id, userId, true, isWatching);
        RequestCamera(userId);
    }

    private void SetCameraActive(int userId, bool active)
    {
        // One this device does not decode is not watched: its tile says why
        var isWatched = active && !IsCameraBlocked(userId);
        if (!(active ? _cameraUsers.TryAdd(userId, isWatched) : _cameraUsers.TryRemove(userId, out _)))
            return;
        // The lists of peers offer to show or hide the camera, so they learn of it too
        _screenWatch?.SetCamera(Model.Id, userId, active, isWatched);
        CameraChanged?.Invoke(userId, active);
    }

    /// <summary>Tells the lists of peers that no camera of the closed session is on any longer.</summary>
    private void ForgetCameras()
    {
        foreach (var userId in _cameraUsers.Keys)
            _screenWatch?.SetCamera(Model.Id, userId, false, false);
        _cameraUsers.Clear();
    }
}
