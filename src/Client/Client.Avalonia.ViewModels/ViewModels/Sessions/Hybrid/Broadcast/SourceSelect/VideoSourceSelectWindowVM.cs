using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Services;
using Client.Tools.AppInfo;
using Client.ViewModels.Dialogs;
using ReactiveUI;
using Shared.Models.Media;

using Result = Client.ViewModels.Dialogs.Result;
using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The dialog that starts a screen share. Where the application can list the windows and monitors
/// itself, the user picks one of them here; where the system owns the choice, the dialog only calls
/// the system one and keeps what it returned.
/// </summary>
public sealed class VideoSourceSelectWindowVM : ReactiveObject
{
    // The tallest picture a camera is asked for
    private const int CameraMaxHeight = 1080;

    // Shown before the first share at a high frame rate, and never again
    private const string HighFrameratePromptKey = "screen.highFramerate";

    // Enough for the 18-point icon of a row on a screen of twice the density
    private const int AppIconPixels = 36;

    private readonly IScreenSourceProvider? _screenSourceProvider;
    private readonly IScreenCastClient? _screenCastClient;
    private readonly IDismissedPromptsRepository _dismissedPrompts;
    private readonly IAudioAppProvider? _audioApps;

    // Kept for the next share where the application is not chosen here
    private readonly string? _savedAudioAppKey;
    private readonly AudioAppOptionVM _noAudioApp = new(null, Strings.Get("source.audio.off"));
    private readonly IMediaCapabilities? _mediaCapabilities;
    private readonly VideoCodec _sessionCodec;
    private readonly IReadOnlyList<EncoderRun> _encoderRuns;

    // The codecs that can be sent from here with their encoders
    private readonly IReadOnlyList<CodecCandidate> _codecCandidates;
    private readonly Func<VideoCodec, int>? _countCannotDecode;

    // The options of the running share, while the dialog changes it
    private readonly ScreenShareSettings _openedWith;

    // What the running share shows, while the dialog changes it; owned by the share
    private readonly VideoInput? _sharedInput;

    // The icons of the applications, one per process, for as long as the dialog lives
    private readonly Dictionary<uint, Task<Bitmap?>> _appIcons = new();

    // Keeps the list of applications current while the dialog is open
    private IDisposable? _audioAppsWatch;

    // The dialog is gone, so a source the system returns from now on has nobody to take it
    private bool _isAbandoned;

    // From then on the advice only marks a codec and never selects it
    private bool _isCodecPicked;
    private bool _isRefreshingSources;

    public ObservableCollection<ScreenSourceItemVM> Windows { get; } = new();

    public ScreenSourceItemVM? SelectedWindow
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ObservableCollection<ScreenSourceItemVM> Monitors { get; } = new();

    public ScreenSourceItemVM? SelectedMonitor
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The applications that play sound, after the entry that shares none.
    /// </summary>
    public ObservableCollection<AudioAppOptionVM> AudioApps { get; } = new();

    public AudioAppOptionVM? SelectedAudioApp
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The heights a large picture can be scaled down to.
    /// </summary>
    public IReadOnlyList<ScreenShareOptionVM> Resolutions { get; }
    public IReadOnlyList<ScreenShareOptionVM> Framerates { get; }

    public ScreenShareOptionVM? SelectedResolution
    {
        get => Resolutions.FirstOrDefault(option => option.IsSelected);
        set
        {
            if (value != null && Resolutions.Contains(value))
                SelectOption(Resolutions, value);
        }
    }

    public ScreenShareOptionVM? SelectedFramerate
    {
        get => Framerates.FirstOrDefault(option => option.IsSelected);
        set
        {
            if (value != null && Framerates.Contains(value))
                SelectOption(Framerates, value);
        }
    }

    public IReadOnlyList<VideoCodecOptionVM> Codecs { get; }

    /// <summary>The codec the user picked; until they do, the recommended one.</summary>
    public VideoCodecOptionVM SelectedCodec
    {
        get;
        private set
        {
            if (field == value)
                return;

            this.RaiseAndSetIfChanged(ref field, value);
            foreach (var option in Codecs)
                option.IsSelected = option == value;
            UpdateCodec();
        }
    }

    public bool IsCameraMode { get; }
    public bool ListsScreens => !IsCameraMode && !UsesSystemPicker;
    public ObservableCollection<CameraDevice> Cameras { get; } = new();

    public CameraDevice? SelectedCamera
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Monitors are being chosen from rather than windows.
    /// </summary>
    public bool IsMonitorsMode
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsWindowsMode));
            this.RaisePropertyChanged(nameof(AudioHint));
        }
    }

    public bool IsWindowsMode => !IsMonitorsMode;

    /// <summary>
    /// The sound is chosen on or off, and comes from what is shown: the window, or for a monitor
    /// the whole system without our own sound.
    /// </summary>
    public bool HasAudioToggle { get; }

    /// <summary>
    /// The sound is chosen by its application, apart from what is shown: the system dialog does not
    /// tell whose window was picked.
    /// </summary>
    public bool HasAudioApps { get; }

    /// <summary>
    /// The sound is chosen in the dialog of the browser, together with what is shown: the dialog here only
    /// tells whether it came.
    /// </summary>
    public bool HasPickedAudio { get; }

    /// <summary>The sound the browser gave with the picked source; null without it, or before the pick.</summary>
    private AudioInput? PickedAudio => HasPickedAudio && SystemInput is { } input ? _screenCastClient!.AudioOf(input) : null;

    public bool IsAudioEnabled
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsAudioDisabled));
            this.RaisePropertyChanged(nameof(AudioHint));
        }
    }

    public bool IsAudioDisabled => !IsAudioEnabled;

    /// <summary>
    /// Where the sound of the share comes from, or null while it is shared silent.
    /// </summary>
    public string? AudioHint => HasPickedAudio
        ? Strings.Get(SystemInput == null ? "source.audio.browser.hint"
            : PickedAudio != null ? "source.audio.browser.on" : "source.audio.browser.off")
        : !IsAudioEnabled ? null : Strings.Get(IsMonitorsMode ? "source.audio.monitor.hint" : "source.audio.window.hint");

    /// <summary>
    /// The browser captures and encodes the screen itself, and at a high frame rate it may well give fewer frames
    /// than asked for; told below the other warnings of such a rate.
    /// </summary>
    public bool IsBrowserFramerateWarned =>
        Client.Core.ApplicationRuntime.IsBrowser && !IsCameraMode && SelectedFramerate?.Value > ScreenShareSettings.HighFramerateThreshold;

    /// <summary>
    /// No application plays sound, so the list holds nothing to choose.
    /// </summary>
    public bool HasNoAudioApps
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The dialog changes a running share rather than starting one.
    /// </summary>
    public bool IsChangingShare => _sharedInput != null;

    /// <summary>
    /// The system shows its own dialog and decides what may be captured.
    /// </summary>
    public bool UsesSystemPicker => _screenCastClient != null;

    /// <summary>
    /// What the user picked in the system dialog.
    /// </summary>
    public VideoInput? SystemInput
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasSystemInput));
            this.RaisePropertyChanged(nameof(SystemInputSize));
            this.RaisePropertyChanged(nameof(AudioHint));
            UpdateBitrate();
            UpdateAdvice();
        }
    }

    public bool HasSystemInput => SystemInput != null;

    /// <summary>
    /// The size of the picked picture, or null when the system did not report it.
    /// </summary>
    public string? SystemInputSize =>
        SystemInput is PipeWireVideoInput { Width: > 0, Height: > 0 } input ? $"{input.Width}×{input.Height}" : null;

    /// <summary>
    /// The system dialog is open.
    /// </summary>
    public bool IsPicking
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string? Error
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The system does not let the application capture the screen, so the lists stay empty.
    /// </summary>
    public bool IsScreenAccessDenied
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The user sets the bitrate; otherwise it is counted from the resolution and the frame rate.
    /// </summary>
    public bool IsCustomBitrate
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsAutoBitrate));
            UpdateBitrate();
        }
    }

    public bool IsAutoBitrate => !IsCustomBitrate;

    public bool IsBitrateOverridden
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string? EncoderBitrateWarning
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The server takes the codec and the resending from us; otherwise they are those of the session.</summary>
    public bool CanChooseCodec { get; }

    /// <summary>The codec the picture goes out in: the selected one, or that of the session where there is no choice.</summary>
    private VideoCodec Codec => CanChooseCodec ? SelectedCodec.Codec : _sessionCodec;

    /// <summary>Lost packets are sent again.</summary>
    public bool IsRtxEnabled
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsRestartingShare));
        }
    }

    /// <summary>The running share cannot take the change as it goes: it starts again, and its viewers lose the picture for a moment.</summary>
    public bool IsRestartingShare => IsChangingShare && CanChooseCodec &&
                                     (Codec != (_openedWith.Codec ?? _sessionCodec) || IsRtxEnabled != _openedWith.IsRtxEnabled);

    /// <summary>Why the codec cannot be sent from here; null when it can.</summary>
    public string? CodecBlockText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>How many participants cannot play the codec; null when all can.</summary>
    public string? AudienceNote
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>A screen would be encoded by the processor, as no video card here takes the codec.</summary>
    public bool IsEncodedInSoftware
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The bitrate as the user typed it, in kbit/s.
    /// </summary>
    public string CustomBitrate
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateBitrate();
        }
    } = "";

    /// <summary>
    /// The automatic choice together with the bitrate it gives right now.
    /// </summary>
    public string AutoBitrateLabel
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = "";

    /// <summary>
    /// How the share is set up right now.
    /// </summary>
    public ScreenShareSettings Settings => new()
    {
        MaxHeight = Resolutions.First(option => option.IsSelected).Value,
        SourceHeight = SystemInput is PipeWireVideoInput { Height: > 0 } input ? input.Height : null,
        Framerate = Framerates.First(option => option.IsSelected).Value,
        BitrateKbps = IsCustomBitrate ? ParseCustomBitrate() : null,
        IsAudioEnabled = HasAudioApps ? SelectedAudioApp?.Key != null : HasPickedAudio ? PickedAudio != null : IsAudioEnabled,
        AudioAppKey = HasAudioApps ? SelectedAudioApp?.Key : _savedAudioAppKey,
        // A server without the choice leaves the one made elsewhere as it was
        Codec = CanChooseCodec ? SelectedCodec.Codec : _openedWith.Codec,
        IsRtxEnabled = IsRtxEnabled
    };

    /// <summary>
    /// The system closed the source of the running share, as it does before it lets another one be picked.
    /// </summary>
    public bool IsSharedInputLost { get; private set; }
    private VideoSettings VideoSettingsHere => IsCameraMode ? VideoSettings.Current.ForCamera() : VideoSettings.Current;

    // By the codec it goes out in, also where the server leaves no choice of it
    private int RecommendedBitrateKbps => (Settings with { Codec = Codec }).RecommendedBitrateKbps;

    public ReactiveCommand<RxVoid, RxVoid> SelectWindowsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SelectMonitorsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> EnableAudioCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> DisableAudioCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SelectAutoBitrateCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SelectCustomBitrateCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> PickSystemSourceCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> CloseCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> GoLive { get; }

    /// <summary>
    /// Closes the dialog; the input is null when the user changed their mind.
    /// </summary>
    public Interaction<ScreenShareRequest?, RxVoid> CloseWindow { get; } = new();
    public Interaction<MessageBoxVM, Result> ShowMessageBox { get; } = new();

    /// <param name="audioApps">The applications the sound is taken from, where it is chosen by its application.</param>
    /// <param name="canShareAudio">The sound of a share can be captured on this system.</param>
    /// <param name="settings">The options the dialog opens with, as they were chosen the last time.</param>
    /// <param name="codec">The codec of the session, for a server without a choice and for a camera not set up yet.</param>
    /// <param name="canChooseCodec">The server takes the codec from us.</param>
    /// <param name="countCannotDecode">How many participants cannot play a codec.</param>
    /// <param name="encoderRuns">How the encoders coped with the shares before.</param>
    /// <param name="sharedInput">What the running share shows, when the dialog changes it, offered again.</param>
    public VideoSourceSelectWindowVM(IScreenSourceProvider? screenSourceProvider, IScreenCastClient? screenCastClient,
        IAudioAppProvider? audioApps, bool canShareAudio, ScreenShareSettings settings,
        IDismissedPromptsRepository dismissedPrompts, VideoInput? sharedInput = null,
        IMediaCapabilities? mediaCapabilities = null, VideoCodec codec = VideoCodec.H264,
        IReadOnlyList<CameraDevice>? cameras = null, string? selectedCameraId = null,
        bool canChooseCodec = false, Func<VideoCodec, int>? countCannotDecode = null,
        IReadOnlyList<EncoderRun>? encoderRuns = null)
    {
        IsCameraMode = cameras != null;
        foreach (var camera in cameras ?? [])
            Cameras.Add(camera);
        SelectedCamera = Cameras.FirstOrDefault(camera => camera.Id == selectedCameraId) ?? Cameras.FirstOrDefault();
        _dismissedPrompts = dismissedPrompts;
        _screenSourceProvider = screenSourceProvider;
        _screenCastClient = screenCastClient;
        _sharedInput = sharedInput;

        if (screenCastClient != null)
            SystemInput = sharedInput;

        settings = settings.Normalize();
        _openedWith = settings;
        _mediaCapabilities = mediaCapabilities;
        _sessionCodec = codec;
        _encoderRuns = encoderRuns ?? [];
        _countCannotDecode = countCannotDecode;
        CanChooseCodec = canChooseCodec;
        Codecs = VideoSending.Codecs(IsCameraMode ? MediaSourceType.Camera : MediaSourceType.Screen)
            .Select(CreateCodecOption).ToArray();
        _codecCandidates = Codecs.Where(option => option.IsAvailable)
            .Select(option => mediaCapabilities?.GetEncoder(option.Codec, VideoSettingsHere) is { } encoder
                ? new CodecCandidate(option.Codec, encoder)
                : null)
            .OfType<CodecCandidate>().ToArray();
        IsRtxEnabled = settings.IsRtxEnabled;
        var saved = Codecs.FirstOrDefault(option => option.Codec == settings.Codec);
        // A running share keeps the codec it goes out in
        _isCodecPicked = saved != null || IsChangingShare;
        SelectedCodec = saved ?? Codecs.FirstOrDefault(option => option.Codec == codec) ?? Codecs[0];

        HasAudioToggle = canShareAudio && screenSourceProvider != null && screenCastClient == null;
        HasAudioApps = canShareAudio && audioApps != null && screenCastClient != null;
        HasPickedAudio = canShareAudio && !IsCameraMode && screenCastClient?.PicksAudio == true;
        IsAudioEnabled = settings.IsAudioEnabled;
        _savedAudioAppKey = settings.AudioAppKey;

        if (HasAudioApps)
        {
            _audioApps = audioApps;

            // Offered until the application plays again; until then it shows by its key
            SelectedAudioApp = settings is { IsAudioEnabled: true, AudioAppKey: { } key }
                ? new AudioAppOptionVM(key, key)
                : _noAudioApp;

            _audioApps!.Changed += OnAudioAppsChanged;
            _audioAppsWatch = _audioApps.Watch();
            UpdateAudioApps();
        }

        // A camera gives no more than 1080 lines, and has no size of its own to keep
        var heights = IsCameraMode
            ? ScreenShareSettings.MaxHeights.Where(height => height is > 0 and <= CameraMaxHeight).ToList()
            : ScreenShareSettings.MaxHeights;
        Resolutions = CreateOptions(heights,
            heights.Contains(settings.MaxHeight) ? settings.MaxHeight : ScreenShareSettings.DefaultMaxHeight,
            height => height == ScreenShareSettings.NativeHeight
                ? Strings.Get("source.resolution.native")
                : Strings.Format("source.resolution.value", ("height", height)), () => Resolutions!,
            height => height is ScreenShareSettings.NativeHeight or >= ScreenShareSettings.HighHeightThreshold);
        Framerates = CreateOptions(ScreenShareSettings.Framerates, settings.Framerate,
            framerate => Strings.Format("source.framerate.value", ("framerate", framerate)), () => Framerates!,
            framerate => framerate > ScreenShareSettings.HighFramerateThreshold);

        // First the codec, which the automatic bitrate depends on
        UpdateAdvice();
        CustomBitrate = (settings.BitrateKbps ?? RecommendedBitrateKbps).ToString(CultureInfo.InvariantCulture);
        IsCustomBitrate = settings.BitrateKbps != null;

        EnableAudioCommand = ReactiveCommand.Create(() => { IsAudioEnabled = true; });
        DisableAudioCommand = ReactiveCommand.Create(() => { IsAudioEnabled = false; });
        var canSetBitrate = this.WatchProperty(nameof(IsBitrateOverridden), vm => !vm.IsBitrateOverridden);
        SelectAutoBitrateCommand = ReactiveCommand.Create(() => { IsCustomBitrate = false; }, canSetBitrate);
        SelectCustomBitrateCommand = ReactiveCommand.Create(() => { IsCustomBitrate = true; }, canSetBitrate);
        SelectWindowsCommand = ReactiveCommand.Create(() => { IsMonitorsMode = false; });
        SelectMonitorsCommand = ReactiveCommand.Create(() => { IsMonitorsMode = true; });
        PickSystemSourceCommand = ReactiveCommand.CreateFromTask(PickSystemSourceAsync);
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync);
        GoLive = ReactiveCommand.CreateFromTask(ConfirmAsync,
            this.WatchProperties(nameof(SelectedWindow), nameof(SelectedMonitor), nameof(IsMonitorsMode),
                    nameof(SystemInput), nameof(IsPicking), nameof(SelectedCamera), nameof(CodecBlockText))
                .Select(vm => !vm.IsPicking && vm.CodecBlockText == null && (IsCameraMode ? vm.SelectedCamera != null : UsesSystemPicker
                    ? vm.SystemInput != null
                    : (vm.IsMonitorsMode ? vm.SelectedMonitor : vm.SelectedWindow) != null)));
    }

    public void LoadSources()
    {
        if (_screenSourceProvider == null)
            return;

        IsScreenAccessDenied = !_screenSourceProvider.RequestAccess();

        Merge(Windows, _screenSourceProvider.GetWindows(), loadIcons: true);
        Merge(Monitors, _screenSourceProvider.GetMonitors(), loadIcons: false);

        // The running share is offered again
        switch (_sharedInput)
        {
            case MonitorVideoInput monitor:
                SelectedMonitor = Monitors.FirstOrDefault(item => item.Source.Handle == monitor.Handle);
                IsMonitorsMode = true;
                break;
            case WindowVideoInput window:
                SelectedWindow = Windows.FirstOrDefault(item => item.Source.Handle == window.Handle);
                IsMonitorsMode = false;
                break;
        }
    }

    /// <summary>
    /// Lists the windows and the monitors again, off the UI thread, while the dialog is open: windows
    /// come and go, and change their titles. The rows that stay keep their place and the choice.
    /// </summary>
    public async Task RefreshSourcesAsync()
    {
        if (_screenSourceProvider is not { } provider || _isRefreshingSources || !ListsScreens || IsScreenAccessDenied)
            return;

        _isRefreshingSources = true;
        try
        {
            var (windows, monitors) = await Task.Run(() => (provider.GetWindows(), provider.GetMonitors()));
            Merge(Windows, windows, loadIcons: true);
            Merge(Monitors, monitors, loadIcons: false);
        }
        catch (Exception)
        {
            // The list stays as it was, the next round tries again
        }
        finally
        {
            _isRefreshingSources = false;
        }
    }

    /// <summary>
    /// The dialog ended without a share: gives a source that was picked back to the system.
    /// </summary>
    public void Abandon()
    {
        _isAbandoned = true;
        StopWatchingAudioApps();

        // Nothing new was picked, and the running share goes on with its own
        if (SystemInput == null || SystemInput == _sharedInput)
            return;

        DropSystemInput();
        _ = _screenCastClient?.CloseAsync();
    }

    /// <summary>
    /// Forgets the picked source, which the system has closed or is about to replace.
    /// </summary>
    public void DropSystemInput()
    {
        // The share gives its source back itself
        if (SystemInput != null && SystemInput == _sharedInput)
            IsSharedInputLost = true;
        else if (SystemInput is PipeWireVideoInput pipeWire)
            pipeWire.Remote.Dispose();

        SystemInput = null;
    }

    private string? BlockTextOf(VideoCodec codec) => _mediaCapabilities == null
        ? null
        : MediaBlockMessages.Get(_mediaCapabilities.GetSendBlock(codec, VideoSettingsHere), codec);

    private VideoCodecOptionVM CreateCodecOption(VideoCodec codec) => new(codec, PickCodec) { BlockText = BlockTextOf(codec) };

    private void PickCodec(VideoCodecOptionVM option)
    {
        _isCodecPicked = true;
        SelectedCodec = option;
    }

    /// <summary>
    /// Marks the codec recommended for the resolution and the rate, and tells what is known of each. Selects it only
    /// until the user picks one.
    /// </summary>
    private void UpdateAdvice()
    {
        // Called while the options are still being made
        if (Resolutions == null || Framerates == null || SelectedCodec == null)
            return;

        var settings = Settings;
        var height = EncoderRun.HeightOf(settings);
        var advice = IsCameraMode
            ? CodecAdvice.ForCamera(_codecCandidates, _sessionCodec)
            : CodecAdvice.ForScreen(_codecCandidates, height, settings.Framerate, _encoderRuns);

        foreach (var option in Codecs)
        {
            var encoder = _codecCandidates.FirstOrDefault(candidate => candidate.Codec == option.Codec)?.Encoder;

            option.IsRecommended = option.Codec == advice;
            option.Details = option.BlockText ?? (encoder == null ? null : CodecAdviceMessages.Describe(encoder,
                IsCameraMode ? null : EncoderRun.Find(_encoderRuns, encoder, height, settings.Framerate)));
        }

        if (!_isCodecPicked && Codecs.FirstOrDefault(option => option.IsRecommended) is { } recommended)
            SelectedCodec = recommended;
    }

    /// <summary>What depends on the codec: whether it can be sent, who can play it, and its encoder.</summary>
    private void UpdateCodec()
    {
        var settings = VideoSettingsHere;
        var bitrateOverride = _mediaCapabilities?.GetScreenShareBitrateOverride(Codec, settings);

        IsBitrateOverridden = bitrateOverride != null;
        EncoderBitrateWarning = bitrateOverride == null ? null : Strings.Format("source.bitrate.encoderOverride.message",
            ("encoder", bitrateOverride.Factory));
        CodecBlockText = BlockTextOf(Codec);
        AudienceNote = MediaBlockMessages.CannotDecode(_countCannotDecode?.Invoke(Codec) ?? 0, Codec);

        // Turned off on purpose, the acceleration is no news; nor is a camera, small enough for the processor
        IsEncodedInSoftware = !IsCameraMode && CodecBlockText == null && HardwareAcceleration.IsEnabled &&
                              _mediaCapabilities?.HasHardwareEncoder(Codec) == false;
        this.RaisePropertyChanged(nameof(IsRestartingShare));
        UpdateBitrate();
    }

    /// <param name="group">The options made here, of which one is selected at a time.</param>
    private List<ScreenShareOptionVM> CreateOptions(IEnumerable<int> values, int selected,
        Func<int, string> label, Func<IReadOnlyList<ScreenShareOptionVM>> group, Func<int, bool>? isDemanding = null) =>
        values.Select(value => new ScreenShareOptionVM(value, label(value), option => SelectOption(group(), option))
        { IsSelected = value == selected, IsDemanding = isDemanding?.Invoke(value) == true }).ToList();

    private void SelectOption(IReadOnlyList<ScreenShareOptionVM> options, ScreenShareOptionVM selected)
    {
        if (selected.IsSelected)
            return;

        foreach (var option in options)
            option.IsSelected = option == selected;

        this.RaisePropertyChanged(nameof(SelectedResolution));
        this.RaisePropertyChanged(nameof(SelectedFramerate));
        this.RaisePropertyChanged(nameof(IsBrowserFramerateWarned));
        UpdateBitrate();
        UpdateAdvice();
    }

    /// <returns>Null when what the user typed is not a bitrate that can be set.</returns>
    private int? ParseCustomBitrate() =>
        int.TryParse(CustomBitrate.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bitrate) &&
        bitrate is > 0 and <= ScreenShareSettings.MaxBitrateKbps
            ? bitrate
            : null;

    /// <summary>
    /// Updates the automatic bitrate label for the current quality settings and codec.
    /// </summary>
    private void UpdateBitrate()
    {
        // Called while the options are still being made
        if (Resolutions == null || Framerates == null)
            return;

        AutoBitrateLabel = Strings.Format("source.bitrate.auto", ("bitrate", (object?)RecommendedBitrateKbps));
    }

    /// <summary>
    /// Brings the rows to the sources: removes those that are gone, takes the new titles, and adds the
    /// new sources in the order the system gives them. A chosen source that is gone is chosen no more.
    /// </summary>
    private void Merge(ObservableCollection<ScreenSourceItemVM> items, IReadOnlyList<ScreenSource> sources, bool loadIcons)
    {
        var byHandle = new Dictionary<IntPtr, ScreenSource>();
        foreach (var source in sources)
            byHandle.TryAdd(source.Handle, source);

        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (!byHandle.TryGetValue(item.Source.Handle, out var source))
            {
                if (item == SelectedWindow)
                    SelectedWindow = null;
                if (item == SelectedMonitor)
                    SelectedMonitor = null;
                items.RemoveAt(i);
            }
            else if (item.Source != source)
                item.Source = source;
        }

        var known = items.Select(item => item.Source.Handle).ToHashSet();
        var index = 0;
        foreach (var source in byHandle.Values)
        {
            if (known.Contains(source.Handle))
            {
                index = items.IndexOf(items.First(item => item.Source.Handle == source.Handle)) + 1;
                continue;
            }

            var item = new ScreenSourceItemVM(source);
            items.Insert(Math.Min(index, items.Count), item);
            index++;
            if (loadIcons)
                _ = LoadIconAsync(item);
        }
    }

    private async Task LoadIconAsync(ScreenSourceItemVM item)
    {
        var processId = item.Source.ProcessId;
        if (processId == 0 || _screenSourceProvider is not { } provider)
            return;

        if (!_appIcons.TryGetValue(processId, out var icon))
        {
            icon = Task.Run(() => DecodeIcon(provider.GetAppIcon(processId)));
            _appIcons[processId] = icon;
        }

        item.Icon = await icon;
    }

    private static Bitmap? DecodeIcon(byte[]? png)
    {
        if (png == null)
            return null;

        try
        {
            using var stream = new MemoryStream(png);
            return Bitmap.DecodeToWidth(stream, AppIconPixels);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Raised on any thread
    private void OnAudioAppsChanged() => Dispatcher.UIThread.Post(UpdateAudioApps);

    /// <summary>
    /// Shows the applications that play sound now. The chosen one stays, even while it is silent:
    /// its sound is taken whenever it plays.
    /// </summary>
    private void UpdateAudioApps()
    {
        // A change posted before the dialog closed
        if (_audioApps == null || _audioAppsWatch == null)
            return;

        var selected = SelectedAudioApp;
        var apps = _audioApps.Apps.Select(app => new AudioAppOptionVM(app.Key, app.Name)).ToList();

        HasNoAudioApps = apps.Count == 0;

        if (selected?.Key != null && apps.FirstOrDefault(app => app.Key == selected.Key) is { } current)
            selected = current;
        else if (selected?.Key != null)
            apps.Insert(0, selected);

        AudioApps.Clear();
        AudioApps.Add(_noAudioApp);

        foreach (var app in apps)
            AudioApps.Add(app);

        SelectedAudioApp = selected ?? _noAudioApp;
    }

    private void StopWatchingAudioApps()
    {
        if (_audioApps == null || _audioAppsWatch == null)
            return;

        _audioApps.Changed -= OnAudioAppsChanged;
        _audioAppsWatch.Dispose();
        _audioAppsWatch = null;
    }

    private async Task PickSystemSourceAsync()
    {
        if (_screenCastClient == null)
            return;

        Error = null;
        IsPicking = true;

        // The system closes the earlier selection before it asks again
        DropSystemInput();

        try
        {
            SystemInput = await _screenCastClient.SelectSourceAsync();

            if (_isAbandoned)
                Abandon();
        }
        catch (ScreenCastException exception)
        {
            Error = Strings.Get(exception.Error == ScreenCastError.PortalUnavailable
                ? "hybrid.screen.portalUnavailable"
                : "hybrid.screen.portalFailed");
        }
        catch (ObjectDisposedException)
        {
            // The session was closed while the system dialog was open
            if (!_isAbandoned)
                await CloseWindow.Handle(null);
        }
        finally
        {
            IsPicking = false;
        }
    }

    private async Task ConfirmAsync()
    {
        VideoInput? input;

        if (IsCameraMode)
            input = SelectedCamera == null ? null : new CameraVideoInput(SelectedCamera.Id);
        else if (UsesSystemPicker)
            input = SystemInput;
        else if (IsMonitorsMode)
            input = SelectedMonitor == null ? null : new MonitorVideoInput(SelectedMonitor.Source.Handle);
        else
            input = SelectedWindow == null ? null : new WindowVideoInput(SelectedWindow.Source.Handle);

        if (input == null)
            return;

        var settings = Settings;

        if (settings.IsHighFramerate && !await ConfirmHighFramerateAsync())
            return;

        var audioInput = CreateAudioInput();
        StopWatchingAudioApps();

        await CloseWindow.Handle(new ScreenShareRequest(input, settings, audioInput));
    }

    /// <returns>Null when the share goes silent.</returns>
    private AudioInput? CreateAudioInput()
    {
        if (HasAudioApps)
            return SelectedAudioApp?.Key is { } key ? new PipeWireAppAudioInput(key, _audioApps!) : null;

        if (HasPickedAudio)
            return PickedAudio;

        if (!HasAudioToggle || !IsAudioEnabled)
            return null;

        var ownProcessId = (uint)Environment.ProcessId;

        // A monitor shares everything but our own sound, which carries the voices of the others.
        // Our own window has nothing else to share.
        if (IsMonitorsMode)
            return new ProcessLoopbackAudioInput(ownProcessId, IsExcluded: true);

        return SelectedWindow?.Source is { ProcessId: not 0 } window && window.ProcessId != ownProcessId
            ? new ProcessLoopbackAudioInput(window.ProcessId, IsExcluded: false)
            : null;
    }

    /// <summary>
    /// Warns once what a high frame rate asks of everyone; a refusal leaves the dialog open.
    /// </summary>
    private async Task<bool> ConfirmHighFramerateAsync()
    {
        if (await _dismissedPrompts.IsDismissedAsync(HighFrameratePromptKey))
            return true;

        var warning = new MessageBoxVM(Icon.Warning, Buttons.OkCancel,
            Strings.Get("source.highFramerate.message"), Strings.Get("source.highFramerate.title"));

        // Remembered as soon as it was seen, whatever the answer
        var result = await ShowMessageBox.Handle(warning);
        await _dismissedPrompts.SetAsync(HighFrameratePromptKey, true);

        return result == Result.Ok;
    }

    private async Task CloseAsync() => await CloseWindow.Handle(null);
}
