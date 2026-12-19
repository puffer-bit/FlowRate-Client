using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;
using Client.Core.Media;
using ReactiveUI;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

public partial class ActiveHybridSessionVM
{
    private readonly ICameraDeviceProvider? _cameras;
    private readonly ICameraPreferencesRepository? _cameraPreferences;
    private CameraVideoInput? _cameraInput;
    private ScreenShareSettings? _cameraSettings;
    private readonly ConcurrentDictionary<int, ScreenStreamVM> _cameraStreamsByUser = new();
    private readonly ConcurrentDictionary<int, VideoDecoding> _cameraDecodings = new();
    private readonly ConcurrentDictionary<int, IVideoSurface> _cameraSurfaces = new();

    /// <summary>
    /// The camera starts at once, with the one used last or the first the platform lists, and the
    /// quality saved before, instead of asking in the dialog of sources; as on a phone, where the
    /// cameras are switched while sending.
    /// </summary>
    public bool StartsCameraWithoutDialog { get; set; }

    private void UpdateVideoTexts()
    {
        StatusBar.UpdateTexts();
        foreach (var stream in ScreenStreams) stream.UpdateTexts();
        UpdateBroadcastBlocks();
        UpdateAudienceNotes();
    }

    private async Task RememberBroadcastAsync(bool camera)
    {
        if (_cameraPreferences == null) return;
        var preferences = await _cameraPreferences.GetAsync();
        await _cameraPreferences.SaveAsync(preferences with { LastWasCamera = camera });
        StatusBar.LastWasCamera = camera;
    }

    private async Task ToggleBroadcastAsync()
    {
        var preferences = _cameraPreferences == null ? new CameraPreferences() : await _cameraPreferences.GetAsync();
        StatusBar.LastWasCamera = preferences.LastWasCamera;
        if (preferences.LastWasCamera)
            await ToggleCameraAsync();
        else
            await ToggleScreenShare();
    }

    private Task ToggleCameraAsync() => RunBroadcastChangeAsync(ToggleCameraCoreAsync);

    private async Task ToggleCameraCoreAsync()
    {
        if (_cameraInput != null)
        {
            _cameraInput = null;
            _cameraSettings = null;
            await _connection.StopCameraAsync();
            StatusBar.IsCameraOn = false;
            return;
        }
        if (_cameras == null || _cameraPreferences == null) return;
        try
        {
            var preferences = await _cameraPreferences.GetAsync();
            var cameras = await Task.Run(_cameras.GetDevices);
            if (IsClosed) return;
            ScreenShareRequest? request;
            if (StartsCameraWithoutDialog)
            {
                var camera = cameras.FirstOrDefault(device => device.Id == preferences.DeviceId) ?? cameras.FirstOrDefault();
                if (camera == null)
                {
                    NotifyBroadcastError(Strings.Get("camera.unavailable"));
                    return;
                }

                // Picked in the settings: nothing falls back to another codec
                var codec = _hybridSession.GetSendCodec(MediaSourceType.Camera, preferences.CaptureSettings);
                if (MediaBlockMessages.Get(_mediaCapabilities.GetSendBlock(codec, SettingsOf(MediaSourceType.Camera)), codec) is { } block)
                {
                    NotifyBroadcastError(block);
                    return;
                }

                request = new ScreenShareRequest(new CameraVideoInput(camera.Id), preferences.CaptureSettings);
            }
            else
            {
                var dialog = new VideoSourceSelectWindowVM(null, null, null, false, preferences.CaptureSettings,
                    _dismissedPrompts, mediaCapabilities: _mediaCapabilities,
                    codec: AutomaticCodec(MediaSourceType.Camera), cameras: cameras, selectedCameraId: preferences.DeviceId,
                    canChooseCodec: _hybridSession.CanChooseStreamSettings, countCannotDecode: CountCannotDecode);
                try { request = await SelectSources.Handle(dialog); }
                catch (UnhandledInteractionException<VideoSourceSelectWindowVM, ScreenShareRequest?>) { return; }
            }
            if (request?.Input is not CameraVideoInput input || IsClosed) return;
            var result = await _connection.StartCameraAsync(input, request.Settings);
            if (IsClosed) return;

            // A failure is told and given up through OnMediaFailed
            if (!result.IsSuccess)
                return;
            _cameraInput = input;
            _cameraSettings = request.Settings;
            StatusBar.IsCameraOn = true;
            StatusBar.LastWasCamera = true;
            await _cameraPreferences.SaveAsync(preferences with
            {
                DeviceId = input.DeviceId, MaxHeight = request.Settings.MaxHeight,
                Framerate = request.Settings.Framerate, BitrateKbps = request.Settings.BitrateKbps,
                Codec = request.Settings.Codec, IsRtxEnabled = request.Settings.IsRtxEnabled,
                LastWasCamera = true
            });
        }
        catch (Exception)
        {
            NotifyBroadcastError(Strings.Get("camera.unavailable"));
        }
    }

    private Task SwitchCameraAsync() => RunBroadcastChangeAsync(SwitchCameraCoreAsync);

    private async Task SwitchCameraCoreAsync()
    {
        if (_cameraInput is not { } current || _cameraSettings is not { } settings || _cameras == null) return;
        try
        {
            var cameras = await Task.Run(_cameras.GetDevices);
            if (IsClosed || cameras.Count < 2 || _cameraInput != current) return;
            var index = cameras.ToList().FindIndex(device => device.Id == current.DeviceId);
            var next = new CameraVideoInput(cameras[(index + 1) % cameras.Count].Id);
            // Switched by the connection, which keeps it over reconnects
            var result = await _connection.StartCameraAsync(next, settings);
            if (IsClosed) return;
            if (result.IsSuccess)
            {
                _cameraInput = next;
                if (_cameraPreferences != null)
                    await _cameraPreferences.SaveAsync((await _cameraPreferences.GetAsync()) with { DeviceId = next.DeviceId });
                return;
            }
            // A capture that could not switch was stopped and could not start again; told through OnMediaFailed
            if (!_hybridSession.IsCameraStarted)
            {
                _cameraInput = null;
                _cameraSettings = null;
                StatusBar.IsCameraOn = false;
            }
        }
        catch (Exception)
        {
            NotifyBroadcastError(Strings.Get("camera.unavailable"));
        }
    }

    private void OnCameraChanged(int userId, bool active) => Dispatcher.UIThread.Post(() =>
    {
        if (IsClosed) return;
        if (!active)
        {
            RemoveCameraStream(userId);
            return;
        }
        if (_cameraStreamsByUser.ContainsKey(userId)) return;
        var stream = CreateStream(userId, MediaSourceType.Camera, _hybridSession.IsWatchingCamera(userId), SetCameraWatched);
        _cameraStreamsByUser[userId] = stream;
        _hybridSession.SetVideoShown(userId, MediaSourceType.Camera, stream.IsPictureShown);
        if (_cameraDecodings.TryGetValue(userId, out var decoding)) stream.PushDecoding(decoding);
        if (_cameraSurfaces.TryGetValue(userId, out var surface)) stream.PushSurface(surface);
        ScreenStreams.Add(stream);
        UpdateCanExpand();
        UpdateAudienceNotes();
    });

    /// <summary>Shows the camera of a user or hides it, from its tile or from a list of peers.</summary>
    private void SetCameraWatched(ScreenStreamVM stream, bool watched)
    {
        // Its track is not taken here, so there is nothing to show
        if (watched && stream.IsWatchBlocked) return;
        _connection.SetCameraWatch(stream.UserId, watched);
        stream.IsWatched = watched;
        if (watched) return;
        SetPlacement(stream, StreamPlacement.Tile);
        if (stream.IsExpanded) ToggleExpanded(stream);
        stream.Clear();
    }

    // Raised on the UI thread by a list of peers, for any session
    private void OnCameraWatchRequested(int sessionId, int userId, bool watched)
    {
        if (sessionId != Model.Id) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsClosed && _cameraStreamsByUser.TryGetValue(userId, out var stream) && stream.IsWatched != watched)
                SetCameraWatched(stream, watched);
        });
    }

    private void RemoveCameraStream(int userId)
    {
        _cameraDecodings.TryRemove(userId, out _);
        if (!_cameraStreamsByUser.TryRemove(userId, out var stream)) return;
        ForgetWatchBlock(userId, MediaSourceType.Camera);
        RemoveStreamTile(stream);
    }
}
