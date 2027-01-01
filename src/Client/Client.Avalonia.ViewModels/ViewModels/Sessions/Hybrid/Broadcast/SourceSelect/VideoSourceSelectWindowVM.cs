using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Application.Ports.Repositories;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Services;
using Client.ViewModels.Dialogs;
using ReactiveUI;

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

    private readonly IScreenCastClient? _screenCastClient;
    private readonly IDismissedPromptsRepository _dismissedPrompts;

    // What the running share shows, while the dialog changes it; owned by the share
    private readonly VideoInput? _sharedInput;

    // The dialog is gone, so a source the system returns from now on has nobody to take it
    private bool _isAbandoned;

    /// <summary>The windows and the monitors; null where the application does not list them.</summary>
    public ScreenSourcesVM? Sources { get; }
    public AudioChoiceVM Audio { get; }
    public CodecChoiceVM Codec { get; }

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

    public bool IsCameraMode { get; }
    public bool ListsScreens => !IsCameraMode && !UsesSystemPicker;
    public ObservableCollection<CameraDevice> Cameras { get; } = new();

    public CameraDevice? SelectedCamera
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// The browser captures and encodes the screen itself, and at a high frame rate it may well give fewer frames
    /// than asked for; told below the other warnings of such a rate.
    /// </summary>
    public bool IsBrowserFramerateWarned =>
        Client.Core.ApplicationRuntime.IsBrowser && !IsCameraMode && SelectedFramerate?.Value > ScreenShareSettings.HighFramerateThreshold;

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
            Audio.SystemInput = value;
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

    /// <summary>The viewers of this share can be let draw on it.</summary>
    public bool HasViewersDrawing { get; }

    public bool CanViewersDraw
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string? Error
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
        IsAudioEnabled = Audio.IsSettingEnabled,
        AudioAppKey = Audio.SettingAppKey,
        Codec = Codec.SettingCodec,
        IsRtxEnabled = Codec.IsRtxEnabled
    };

    /// <summary>
    /// The system closed the source of the running share, as it does before it lets another one be picked.
    /// </summary>
    public bool IsSharedInputLost { get; private set; }

    // By the codec it goes out in, also where the server leaves no choice of it
    private int RecommendedBitrateKbps => (Settings with { Codec = Codec.SentCodec }).RecommendedBitrateKbps;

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

    public VideoSourceSelectWindowVM(VideoSourceSelectOptions options)
    {
        IsCameraMode = options.Cameras != null;
        foreach (var camera in options.Cameras ?? [])
            Cameras.Add(camera);
        SelectedCamera = Cameras.FirstOrDefault(camera => camera.Id == options.SelectedCameraId) ?? Cameras.FirstOrDefault();
        _dismissedPrompts = options.DismissedPrompts;
        _screenCastClient = options.ScreenCastClient;
        _sharedInput = options.SharedInput;
        HasViewersDrawing = options.CanViewersDraw != null;
        CanViewersDraw = options.CanViewersDraw == true;

        var settings = options.Settings.Normalize();
        var screenSources = options.ScreenSources;
        if (screenSources != null)
            Sources = new ScreenSourcesVM(screenSources, _sharedInput);
        Audio = new AudioChoiceVM(settings, options.CanShareAudio, IsCameraMode, screenSources != null,
            _screenCastClient, options.AudioApps);
        Codec = new CodecChoiceVM(options, settings, IsChangingShare);

        if (_screenCastClient != null)
            SystemInput = _sharedInput;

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

        Codec.WatchProperty(nameof(CodecChoiceVM.SentCodec), codec => codec.SentCodec)
            .Subscribe(_ => UpdateBitrate());
        Sources?.WatchProperty(nameof(ScreenSourcesVM.IsMonitorsMode), sources => sources.IsMonitorsMode)
            .Subscribe(isMonitorsMode => Audio.IsMonitorsMode = isMonitorsMode);

        var canSetBitrate = Codec.WatchProperty(nameof(CodecChoiceVM.IsBitrateOverridden), codec => !codec.IsBitrateOverridden);
        SelectAutoBitrateCommand = ReactiveCommand.Create(() => { IsCustomBitrate = false; }, canSetBitrate);
        SelectCustomBitrateCommand = ReactiveCommand.Create(() => { IsCustomBitrate = true; }, canSetBitrate);
        PickSystemSourceCommand = ReactiveCommand.CreateFromTask(PickSystemSourceAsync);
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync);

        var hasListedSource = Sources?.WatchProperties(nameof(ScreenSourcesVM.SelectedWindow),
                nameof(ScreenSourcesVM.SelectedMonitor), nameof(ScreenSourcesVM.IsMonitorsMode))
            .Select(sources => sources.SelectedInput != null) ?? Observable.Return(false);
        var isCodecBlocked = Codec.WatchProperty(nameof(CodecChoiceVM.CodecBlockText), codec => codec.CodecBlockText != null);
        var hasSource = this.WatchProperties(nameof(SystemInput), nameof(IsPicking), nameof(SelectedCamera))
            .CombineLatest(hasListedSource, (vm, isListedChosen) => !vm.IsPicking && (IsCameraMode
                ? vm.SelectedCamera != null
                : UsesSystemPicker ? vm.SystemInput != null : isListedChosen));
        GoLive = ReactiveCommand.CreateFromTask(ConfirmAsync,
            hasSource.CombineLatest(isCodecBlocked, (isReady, isBlocked) => isReady && !isBlocked));
    }

    public void LoadSources() => Sources?.Load();

    /// <summary>
    /// Lists the windows and the monitors again while the dialog is open.
    /// </summary>
    public Task RefreshSourcesAsync() => ListsScreens && Sources != null ? Sources.RefreshAsync() : Task.CompletedTask;

    /// <summary>
    /// The dialog ended without a share: gives a source that was picked back to the system.
    /// </summary>
    public void Abandon()
    {
        _isAbandoned = true;
        Audio.Stop();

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

    /// <summary>
    /// Marks the codec recommended for the resolution and the rate.
    /// </summary>
    private void UpdateAdvice()
    {
        // Called while the options are still being made
        if (Resolutions == null || Framerates == null || Codec == null)
            return;

        var settings = Settings;
        Codec.UpdateAdvice(EncoderRun.HeightOf(settings), settings.Framerate);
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
        else
            input = Sources?.SelectedInput;

        if (input == null)
            return;

        var settings = Settings;

        if (settings.IsHighFramerate && !await ConfirmHighFramerateAsync())
            return;

        var audioInput = Audio.CreateInput(Sources is { IsMonitorsMode: false } ? Sources.SelectedWindow?.Source : null);
        Audio.Stop();

        await CloseWindow.Handle(new ScreenShareRequest(input, settings, audioInput,
            HasViewersDrawing ? CanViewersDraw : null));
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
