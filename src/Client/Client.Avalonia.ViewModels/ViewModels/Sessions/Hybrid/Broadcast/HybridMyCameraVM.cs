using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;
using Client.Core.Media;
using ReactiveUI;
using Shared.Models.Media;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Our own camera: starting it (from the dialog, or straight away on a phone) and switching between cameras.
/// </summary>
public sealed partial class HybridMyCameraVM : ReactiveObject
{
    private readonly HybridSessionContext _context;
    private readonly IHybridSession _session;
    private readonly HybridSessionConnection _connection;
    private readonly HybridPopUpsVM _popUps;
    private readonly HybridBroadcastGate _gate;
    private readonly HybridPeersVM _peers;
    private readonly Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> _selectSources;
    private readonly ICameraDeviceProvider? _cameras;
    private readonly ICameraPreferencesRepository? _preferences;
    private readonly IMediaCapabilities _mediaCapabilities;
    private readonly IDismissedPromptsRepository _dismissedPrompts;

    // See HybridSessionServices.StartsCameraWithoutDialog
    private readonly bool _startsWithoutDialog;

    private CameraVideoInput? _input;
    private ScreenShareSettings? _settings;

    /// <summary>Our camera is being sent to the session.</summary>
    public bool IsOn
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool HasCamera => _cameras != null;

    /// <summary>Starts the camera, or stops the running one.</summary>
    public ReactiveCommand<RxVoid, RxVoid> ToggleCommand { get; }

    /// <summary>Moves to the next camera the device has.</summary>
    public ReactiveCommand<RxVoid, RxVoid> SwitchCommand { get; }

    public HybridMyCameraVM(HybridSessionContext context, IHybridSession session, HybridSessionConnection connection,
        HybridPopUpsVM popUps, HybridBroadcastGate gate, HybridPeersVM peers,
        Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> selectSources, HybridSessionServices services)
    {
        _context = context;
        _session = session;
        _connection = connection;
        _popUps = popUps;
        _gate = gate;
        _peers = peers;
        _selectSources = selectSources;
        _cameras = services.Cameras;
        _preferences = services.CameraPreferences;
        _mediaCapabilities = services.MediaCapabilities;
        _dismissedPrompts = services.DismissedPrompts;
        _startsWithoutDialog = services.StartsCameraWithoutDialog;

        ToggleCommand = ReactiveCommand.CreateFromTask(ToggleAsync,
            gate.Allows(nameof(gate.CanToggleCamera), g => g.CanToggleCamera && HasCamera));
        SwitchCommand = ReactiveCommand.CreateFromTask(SwitchAsync, gate.CanChangeVideo());
    }

    private Task ToggleAsync() => _gate.RunAsync(ToggleCoreAsync);

    private async Task ToggleCoreAsync()
    {
        if (_input != null)
        {
            Forget();
            await _connection.StopCameraAsync();
            return;
        }

        if (_cameras == null || _preferences == null)
            return;

        try
        {
            var preferences = await _preferences.GetAsync();
            var request = await SelectAsync(_cameras, preferences);
            if (request?.Input is not CameraVideoInput input || _context.IsClosed)
                return;

            var result = await _connection.StartCameraAsync(input, request.Settings);

            // The server was lost while the dialog was open: nothing was started, so no event tells of it
            if (!_context.IsClosed && result.Error == Shared.Enums.ErrorCode.NotConnected)
                _popUps.ShowBroadcastError(Strings.Get("hybrid.serverAway.action"));

            // A failure comes back as MediaFailedEvent
            if (_context.IsClosed || !result.IsSuccess)
                return;

            _input = input;
            _settings = request.Settings;
            IsOn = true;
            _gate.NoteLastBroadcast(isCamera: true);
            await SavePreferencesAsync(_preferences, preferences, input, request.Settings);
        }
        catch (Exception)
        {
            _popUps.ShowBroadcastError(Strings.Get("camera.unavailable"));
        }
    }

    /// <returns>Null when the user changed their mind, nothing can be sent, or the session closed meanwhile.</returns>
    private async Task<ScreenShareRequest?> SelectAsync(ICameraDeviceProvider devices, CameraPreferences preferences)
    {
        var cameras = await Task.Run(devices.GetDevices);
        if (_context.IsClosed)
            return null;

        if (_startsWithoutDialog)
        {
            var camera = cameras.FirstOrDefault(device => device.Id == preferences.DeviceId) ?? cameras.FirstOrDefault();
            if (camera == null)
            {
                _popUps.ShowBroadcastError(Strings.Get("camera.unavailable"));
                return null;
            }

            // Picked in the settings, so we don't fall back to another codec
            var codec = _session.GetSendCodec(MediaSourceType.Camera, preferences.CaptureSettings);
            if (MediaBlockMessages.Get(_mediaCapabilities.GetSendBlock(codec,
                    HybridBroadcastGate.SettingsOf(MediaSourceType.Camera)), codec) is { } block)
            {
                _popUps.ShowBroadcastError(block);
                return null;
            }

            return new ScreenShareRequest(new CameraVideoInput(camera.Id), preferences.CaptureSettings);
        }

        var dialog = new VideoSourceSelectWindowVM(
            VideoSourceSelectOptions.ForCamera(preferences.CaptureSettings, _dismissedPrompts, cameras, preferences.DeviceId) with
            {
                MediaCapabilities = _mediaCapabilities,
                SessionCodec = _gate.AutomaticCodec(MediaSourceType.Camera),
                CanChooseCodec = _session.CanChooseStreamSettings,
                CountCannotDecode = _peers.CountCannotDecode
            });

        try
        {
            return await _selectSources.Handle(dialog);
        }
        catch (UnhandledInteractionException<VideoSourceSelectWindowVM, ScreenShareRequest?>)
        {
            return null;
        }
    }

    // The camera and its quality are offered again next time, and the next broadcast starts the camera
    private static Task SavePreferencesAsync(ICameraPreferencesRepository repository, CameraPreferences preferences,
        CameraVideoInput input, ScreenShareSettings settings) =>
        repository.SaveAsync(preferences with
        {
            DeviceId = input.DeviceId, MaxHeight = settings.MaxHeight,
            Framerate = settings.Framerate, BitrateKbps = settings.BitrateKbps,
            Codec = settings.Codec, IsRtxEnabled = settings.IsRtxEnabled,
            LastWasCamera = true
        });

    private Task SwitchAsync() => _gate.RunAsync(SwitchCoreAsync);

    private async Task SwitchCoreAsync()
    {
        if (_input is not { } current || _settings is not { } settings || _cameras == null)
            return;

        try
        {
            var cameras = await Task.Run(_cameras.GetDevices);
            if (_context.IsClosed || cameras.Count < 2 || _input != current)
                return;

            var index = cameras.ToList().FindIndex(device => device.Id == current.DeviceId);
            var next = new CameraVideoInput(cameras[(index + 1) % cameras.Count].Id);

            // The connection switches it and keeps it over reconnects
            var result = await _connection.StartCameraAsync(next, settings);
            if (_context.IsClosed)
                return;

            if (result.IsSuccess)
            {
                _input = next;
                if (_preferences != null)
                    await _preferences.SaveAsync((await _preferences.GetAsync()) with { DeviceId = next.DeviceId });
                return;
            }

            // The old capture stopped and the new one couldn't start; MediaFailedEvent explains why
            if (!_session.IsCameraStarted)
                Forget();
        }
        catch (Exception)
        {
            _popUps.ShowBroadcastError(Strings.Get("camera.unavailable"));
        }
    }

    private void Forget()
    {
        _input = null;
        _settings = null;
        IsOn = false;
    }
}
