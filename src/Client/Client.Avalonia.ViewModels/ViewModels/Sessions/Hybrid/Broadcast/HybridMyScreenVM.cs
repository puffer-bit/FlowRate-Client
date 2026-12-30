using System;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Media;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Application.Sessions.Hybrid;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid.Events;
using ReactiveUI;
using Shared.Models.Media;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// Our own screen share: the dialog that starts and changes it, the share itself, and giving the source back
/// to the system when it ends.
/// </summary>
public sealed partial class HybridMyScreenVM : ReactiveObject, IDisposable
{
    private readonly HybridSessionContext _context;
    private readonly IHybridSession _session;
    private readonly HybridSessionConnection _connection;
    private readonly HybridPopUpsVM _popUps;
    private readonly HybridBroadcastGate _gate;
    private readonly HybridPeersVM _peers;
    private readonly HybridSessionBus _bus;
    private readonly Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> _selectSources;
    private readonly ISoundService _sounds;
    private readonly IScreenCastClient? _screenCastClient;
    private readonly IScreenSourceProvider? _screenSources;
    private readonly IAudioAppProvider? _audioApps;
    private readonly IMediaCapabilities _mediaCapabilities;
    private readonly IScreenShareSettingsRepository _screenShareSettings;
    private readonly IDismissedPromptsRepository _dismissedPrompts;
    private readonly ICameraPreferencesRepository? _cameraPreferences;

    // How the encoder copes with our screen, for the advice on the next share; null with nowhere to keep it
    private readonly EncoderRunRecorder? _encoderRuns;

    // What we show, kept for as long as the share lasts so it can be started again after a reconnect
    private VideoInput? _input;

    // How we show it, as set up in the dialog; kept together with the input
    private ScreenShareSettings? _settings;

    // The dialog that starts a share, while it's open
    private VideoSourceSelectWindowVM? _sourceSelect;

    /// <summary>Our screen is being sent to the session.</summary>
    public bool IsOn
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// We hold a source to share, from the moment it's picked until the share is stopped, reconnects included.
    /// The display is kept awake for this long.
    /// </summary>
    public bool IsSharing
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool CanCapture => _screenCastClient != null || _screenSources != null;

    /// <summary>Starts a share with the dialog, or stops the running one.</summary>
    public ReactiveCommand<RxVoid, RxVoid> ToggleCommand { get; }

    /// <summary>Changes what the running share shows and how.</summary>
    public ReactiveCommand<RxVoid, RxVoid> ChangeCommand { get; }

    public HybridMyScreenVM(HybridSessionContext context, IHybridSession session, HybridSessionConnection connection,
        HybridPopUpsVM popUps, HybridBroadcastGate gate, HybridPeersVM peers,
        HybridSessionBus bus, Interaction<VideoSourceSelectWindowVM, ScreenShareRequest?> selectSources,
        HybridSessionServices services, IScreenCastClient? screenCastClient)
    {
        _context = context;
        _session = session;
        _connection = connection;
        _popUps = popUps;
        _gate = gate;
        _peers = peers;
        _bus = bus;
        _selectSources = selectSources;
        _sounds = services.Sounds;
        _screenCastClient = screenCastClient;
        _screenSources = services.ScreenSources;
        _audioApps = services.AudioApps;
        _mediaCapabilities = services.MediaCapabilities;
        _screenShareSettings = services.ScreenShareSettings;
        _dismissedPrompts = services.DismissedPrompts;
        _cameraPreferences = services.CameraPreferences;
        _encoderRuns = services.EncoderRuns is { } encoderRuns ? new EncoderRunRecorder(encoderRuns) : null;

        ToggleCommand = ReactiveCommand.CreateFromTask(ToggleAsync,
            gate.Allows(nameof(gate.CanToggleScreen), g => g.CanToggleScreen));
        ChangeCommand = ReactiveCommand.CreateFromTask(ChangeAsync, gate.CanChangeVideo());
    }

    public void Dispose()
    {
        if (_input is PipeWireVideoInput pipeWire)
            pipeWire.Remote.Dispose();

        _encoderRuns?.Finish();
        _input = null;
        _settings = null;
    }

    private Task ToggleAsync() => _gate.RunAsync(ToggleCoreAsync);

    private async Task ToggleCoreAsync()
    {
        if (_input != null)
        {
            await StopAsync();
            return;
        }

        var (request, _) = await SelectAsync(null, await _screenShareSettings.GetAsync());

        if (request == null)
            return;

        _input = request.Input;
        IsSharing = true;
        _settings = request.Settings;

        if (_context.IsClosed)
        {
            ReleaseInput();
            return;
        }

        await StartAsync(request.Input, request.Settings, request.AudioInput);

        // Offered again by the next dialog
        await _screenShareSettings.SaveAsync(request.Settings);
    }

    /// <summary>
    /// Changes what the running share shows and how, in the same dialog that started it.
    /// The viewers keep watching through the change.
    /// </summary>
    private async Task ChangeAsync()
    {
        if (_input is not { } sharedInput || _settings is not { } sharedSettings)
            return;

        var (request, isSharedInputLost) = await SelectAsync(sharedInput, sharedSettings);

        // Stopped or changed meanwhile, by the system or by a reconnect that couldn't bring it back
        if (_input != sharedInput)
        {
            if (request != null && request.Input != sharedInput)
                ReleaseInput(request.Input, closeCast: _input == null);

            return;
        }

        if (request == null)
        {
            // The system took the source away for a new pick, and the user gave up on it
            if (isSharedInputLost)
                await StopAsync();

            return;
        }

        if (_context.IsClosed)
        {
            if (request.Input != sharedInput)
                ReleaseInput(request.Input, closeCast: false);

            return;
        }

        // Lost while the dialog was open. The share goes on as it was, if the system left it its source
        if (_context.IsServerAway)
        {
            if (request.Input != sharedInput)
                ReleaseInput(request.Input, closeCast: false);

            _popUps.ShowBroadcastError(Strings.Get("hybrid.serverAway.action"));

            if (isSharedInputLost)
                await StopAsync();

            return;
        }

        _input = request.Input;
        _settings = request.Settings;

        var result = await _connection.ChangeScreenShareAsync(request.Input, request.Settings, request.AudioInput);

        // The track was rebuilt on the new source, so the old one can go; the system has closed it already
        if (request.Input != sharedInput)
            ReleaseInput(sharedInput, closeCast: false);

        if (_context.IsClosed)
            return;

        if (result.IsSuccess)
            IsOn = true;
        else
        {
            // The session has already stopped the share; the connection mustn't bring it back
            await _connection.StopScreenShareAsync();
            _sounds.Play(SoundEvent.ScreenShareStop);
            IsOn = false;
            ReleaseInput();

            // A capture that didn't start says why, such as its encoder's error
            var details = result.Error == Shared.Enums.ErrorCode.UnsupportedMedia ? _connection.LastCaptureFailure : null;
            if (!result.IsRejected)
                _popUps.ShowBroadcastError(Strings.Format("hybrid.screen.startFailed", ("reason", details ?? result.ToString())));
        }

        await _screenShareSettings.SaveAsync(request.Settings);
    }

    /// <param name="sharedInput">What the running share shows, when the dialog is changing it.</param>
    /// <returns>
    /// Null when the user changed their mind or nothing can be captured, and whether the system closed
    /// the source of the running share along the way.
    /// </returns>
    private async Task<(ScreenShareRequest? Request, bool IsSharedInputLost)> SelectAsync(
        VideoInput? sharedInput, ScreenShareSettings settings)
    {
        if (!CanCapture)
            return (null, false);

        var encoderRuns = _encoderRuns == null ? [] : await _encoderRuns.GetRunsAsync();

        var dialog = new VideoSourceSelectWindowVM(VideoSourceSelectOptions.ForScreen(settings, _dismissedPrompts) with
        {
            ScreenSources = _screenSources,
            ScreenCastClient = _screenCastClient,
            AudioApps = _mediaCapabilities.CanCaptureScreenAudio ? _audioApps : null,
            CanShareAudio = _mediaCapabilities.CanCaptureScreenAudio,
            SharedInput = sharedInput,
            MediaCapabilities = _mediaCapabilities,
            SessionCodec = _gate.AutomaticCodec(MediaSourceType.Screen),
            CanChooseCodec = _session.CanChooseStreamSettings,
            CountCannotDecode = _peers.CountCannotDecode,
            EncoderRuns = encoderRuns
        });
        ScreenShareRequest? request = null;

        _sourceSelect = dialog;

        try
        {
            request = await _selectSources.Handle(dialog);
        }
        catch (UnhandledInteractionException<VideoSourceSelectWindowVM, ScreenShareRequest?>)
        {
            // No window to show the dialog in
        }
        finally
        {
            _sourceSelect = null;
        }

        if (request == null)
            dialog.Abandon();

        return (request, dialog.IsSharedInputLost);
    }

    // The connection keeps the share over reconnects and changes of media settings.
    // A failure comes back as MediaFailedEvent
    private async Task StartAsync(VideoInput input, ScreenShareSettings settings, AudioInput? audioInput)
    {
        var result = await _connection.StartScreenShareAsync(input, settings, audioInput);

        if (_context.IsClosed)
            return;

        // The server was lost while the dialog was open: nothing was started, so no event tells of it
        if (result.Error == Shared.Enums.ErrorCode.NotConnected)
        {
            ReleaseInput();
            _popUps.ShowBroadcastError(Strings.Get("hybrid.serverAway.action"));
            return;
        }

        if (!result.IsSuccess)
            return;

        IsOn = true;
        await RememberScreenWasLastAsync();
        _sounds.Play(SoundEvent.ScreenShareStart);
    }

    // The next press of the broadcast button starts the screen again, not the camera
    private async Task RememberScreenWasLastAsync()
    {
        if (_cameraPreferences == null)
            return;

        var preferences = await _cameraPreferences.GetAsync();
        await _cameraPreferences.SaveAsync(preferences with { LastWasCamera = false });
        _gate.NoteLastBroadcast(isCamera: false);
    }

    /// <param name="details">Why the capture didn't start, such as its encoder's error; null when unknown.</param>
    private async Task OnFailedAsync(RequestResult result, string? details)
    {
        // Stop first: the source goes back to the system only once nothing is trying to capture it
        await _connection.StopScreenShareAsync();

        if (_context.IsClosed)
            return;

        IsOn = false;
        ReleaseInput();
        await _bus.PublishAsync(new OwnScreenShareEndedEvent(Failed: true));

        // Rejections are reported by the main window
        if (!result.IsRejected)
            _popUps.ShowBroadcastError(Strings.Format("hybrid.screen.startFailed", ("reason", details ?? result.ToString())));
    }

    private async Task StopAsync()
    {
        await _bus.PublishAsync(new OwnScreenShareEndedEvent(Failed: false));

        if (IsOn)
            _sounds.Play(SoundEvent.ScreenShareStop);

        IsOn = false;

        // The track goes first: closing the source under a running capture makes it report an error
        await _connection.StopScreenShareAsync();

        ReleaseInput();
    }

    // Gives the source back to the system, which then stops showing that the screen is being shared
    private void ReleaseInput()
    {
        var input = _input;
        _encoderRuns?.Finish();
        _input = null;
        IsSharing = false;
        _settings = null;

        if (input != null)
            ReleaseInput(input, closeCast: true);
    }

    /// <param name="closeCast">Ends the system capture as well, which holds one source at a time.</param>
    private void ReleaseInput(VideoInput input, bool closeCast)
    {
        if (input is PipeWireVideoInput pipeWire)
            pipeWire.Remote.Dispose();

        if (closeCast && _screenCastClient != null)
            _ = _screenCastClient.CloseAsync();
    }
}
