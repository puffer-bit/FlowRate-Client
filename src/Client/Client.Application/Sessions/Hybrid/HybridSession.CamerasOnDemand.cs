using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Core.Users;
using Shared.Enums;
using Shared.Models.Media;
using Shared.Protocol;

namespace Client.Application.Sessions.Hybrid;

/// <summary>
/// The cameras of others, asked for one by one as their screens are: a camera that is announced is asked for by
/// itself, a hidden one is paused on the SFU, and one this device does not decode is never sent to us.
/// </summary>
public sealed partial class HybridSession
{
    private readonly IMediaCapabilities? _capabilities;

    // The cameras the server sends us, each with the transport it was asked for on: a new one starts without any.
    // Touched in the peer work only, as the transport the list of the cameras was loaded for
    private readonly Dictionary<int, IWebRTCTransport> _receivedCameras = [];
    private IWebRTCTransport? _camerasLoadedFor;

    // False once the host gave the cameras up
    private volatile bool _areCamerasWanted = true;

    private const int CameraRequestAttempts = 3;
    private static readonly TimeSpan CameraRequestRetryDelay = TimeSpan.FromSeconds(2);

    public bool IsCameraOnDemand =>
        HasServerFeature(ServerFeatures.CameraOnDemand) && !_coordinatorSession.GetCurrentUser().IsBot;

    public void WatchCameras()
    {
        if (IsCameraOnDemand)
            EnqueueCameraWork(LoadCamerasAsync, 1);
    }

    private void RequestCamera(int userId)
    {
        if (IsCameraOnDemand && userId != _coordinatorSession.GetCurrentUser().Id)
            EnqueueCameraWork(attempt => SyncCameraAsync(userId, attempt), 1);
    }

    private void SetCamerasWanted(bool areWanted)
    {
        _areCamerasWanted = areWanted;

        foreach (var userId in _cameraUsers.Keys)
            RequestCamera(userId);
    }

    /// <summary>
    /// Runs <paramref name="work"/> in the peer work, and again after a pause outside of it while it returns false,
    /// so that the other events do not wait for the retries.
    /// </summary>
    private void EnqueueCameraWork(Func<int, Task<bool>> work, int attempt) => _ = Task.Run(async () =>
    {
        try
        {
            for (; attempt <= CameraRequestAttempts; attempt++)
            {
                var current = attempt;

                if (await EnqueuePeerWork(() => work(current)))
                    return;

                await Task.Delay(CameraRequestRetryDelay, _lifetime.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
        catch (Exception exception)
        {
            // Nobody awaits it
            LogPeerEventFailed(exception, Model.Id, nameof(WatchCameras));
        }
    });

    /// <summary>
    /// Learns which cameras are on from the server, as some came on before us or while we were away, and asks for
    /// them. Those announced later are asked for as they come.
    /// </summary>
    /// <returns>False to try again.</returns>
    private async Task<bool> LoadCamerasAsync(int attempt)
    {
        var transport = _webRTCService;

        if (IsDisposed || _camerasLoadedFor == transport)
            return true;

        var (result, peers) = await _coordinatorSession.GetAllHybridSessionPeers(Model.Id);

        // A new transport loads them anew once it is up
        if (IsDisposed || transport != _webRTCService)
            return true;

        if (!result.IsSuccess || peers == null)
        {
            LogCameraListFailed(Model.Id, result.Error, attempt);
            return false;
        }

        _camerasLoadedFor = transport;
        var selfId = _coordinatorSession.GetCurrentUser().Id;

        foreach (var peer in peers.Values.Where(peer => peer.IsCameraActive && peer.UserId != selfId))
        {
            SetVideoStream(peer.UserId, MediaSourceType.Camera, peer.CameraStream);
            SetCameraActive(peer.UserId, true);
            RequestCamera(peer.UserId);
        }

        return true;
    }

    /// <summary>A camera announced, anew or for the first time: its producer is another one, so it is asked for again.</summary>
    private Task StartCameraOnDemandAsync(int userId)
    {
        // Before the list is loaded the camera comes with it: the server gives nothing until we are connected
        if (!IsCameraOnDemand || _camerasLoadedFor != _webRTCService)
            return Task.CompletedTask;

        _receivedCameras.Remove(userId);
        SetCameraActive(userId, true);
        RequestCamera(userId);

        return Task.CompletedTask;
    }

    /// <summary>Brings the server in step with whether the camera of the user is watched now.</summary>
    /// <returns>False to try again.</returns>
    private async Task<bool> SyncCameraAsync(int userId, int attempt)
    {
        var transport = _webRTCService;
        var isWanted = _areCamerasWanted && IsWatchingCamera(userId) && !IsUserBlocked(userId);
        var isReceived = _receivedCameras.TryGetValue(userId, out var receivedOn) && receivedOn == transport;

        if (IsDisposed || _camerasLoadedFor != transport || isWanted == isReceived)
            return true;

        var (result, inbounds) = await _coordinatorSession.SetVideoWatchInHybridSession(Model.Id, userId,
            MediaSourceType.Camera, isWanted);

        // The rejoin released the consumer with the transport
        if (IsDisposed || transport != _webRTCService)
            return true;

        if (!result.IsSuccess || (isWanted && inbounds == null))
        {
            LogCameraRequestFailed(Model.Id, userId, result.Error, attempt);

            // Turned off meanwhile: its stop is on the way
            return result.Error is ErrorCode.MediaNotActive or ErrorCode.PeerNotFound;
        }

        if (isWanted)
        {
            // One the transport knows already, paused before, is left alone
            transport.RegisterInbound(inbounds!.Video, PeerPlayback.Default.EffectiveVolume);
            _receivedCameras[userId] = transport;
        }
        else
            _receivedCameras.Remove(userId);

        LogCameraReceivedChanged(Model.Id, userId, isWanted);
        return true;
    }

    /// <summary>This device does not decode the camera, by its codec and the settings. Our own is only previewed.</summary>
    private bool IsCameraBlocked(int userId)
    {
        if (userId == _coordinatorSession.GetCurrentUser().Id)
            return false;

        var stream = GetVideoStream(userId, MediaSourceType.Camera);
        var codec = stream.Codec.ToVideoCodec();
        var settings = VideoSettings.Current.ForCamera();

        return (_capabilities?.GetWatchBlock(codec, stream.Profile, settings) ??
                VideoWatch.BySettings(codec, stream.Profile, settings)) != VideoWatchBlock.None;
    }
}
