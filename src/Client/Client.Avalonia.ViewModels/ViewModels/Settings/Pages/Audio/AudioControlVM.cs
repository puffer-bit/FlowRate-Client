using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Application.Settings;
using Client.Application.Settings.Search;
using Client.Application.Attenuation;
using Client.Application.Sounds;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Services;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Settings.Pages;

public sealed class AudioControlVM : ReactiveObject, ISettingVM, IDisposable
{
    private static readonly TimeSpan SettingsSaveDelay = TimeSpan.FromMilliseconds(300);

    private static readonly SoundEvent[] SoundDisplayOrder =
    [
        // Connection and participants.
        SoundEvent.Connected, SoundEvent.Disconnected,
        SoundEvent.Join, SoundEvent.Leave, SoundEvent.UserKicked,
        // Calls and chat notifications.
        SoundEvent.CallIncoming, SoundEvent.Message, SoundEvent.MessageSent,
        SoundEvent.Mention, SoundEvent.Poke,
        // Microphone and playback controls.
        SoundEvent.Unmute, SoundEvent.Mute, SoundEvent.Undeafen, SoundEvent.Deafen,
        SoundEvent.PushToTalkStart, SoundEvent.PushToTalkStop,
        // Screen sharing and other status changes.
        SoundEvent.ScreenShareStart, SoundEvent.ScreenShareStop,
        SoundEvent.Afk, SoundEvent.Warning, SoundEvent.Error
    ];

    public string Name => SettingText.TabName("audio");
    public SettingTabType Type => SettingTabType.Audio;
    public IReadOnlyList<SettingAnchor> Anchors =>
    [
        new("audio.microphone", "settings.audio.section.microphone"),
        new("audio.output", "settings.audio.section.output"),
        new("audio.transfer", "settings.audio.section.transfer"),
        new("audio.sounds", "settings.audio.section.sounds"),
        new("audio.attenuation", "settings.audio.section.attenuation")
    ];

    public bool IsEnabled => true;

    /// <summary>
    /// Whether the microphone and the output can be set: the voice runs here, which the browser has
    /// without the rest of the media.
    /// </summary>
    public bool IsVoiceEnabled => MediaRuntime.IsVoiceEnabled;

    /// <summary>What the audio of this platform can do; everything while the voice is off, as nothing is asked.</summary>
    public AudioCapabilities Capabilities { get; }

    /// <summary>Whether the voice gate can wait for a voice here.</summary>
    public bool IsVoiceDetectionAvailable => Capabilities.HasVoiceDetection;

    /// <summary>Whether the output device can be chosen here; otherwise the system default one plays.</summary>
    public bool CanChooseOutputDevice => Capabilities.CanChooseOutputDevice;

    /// <summary>
    /// Whether the devices stay hidden until the user lets the app use the microphone, as in a browser.
    /// </summary>
    public bool IsDeviceAccessNeeded
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Why the microphone was not given, in the words of the platform.</summary>
    public string? DeviceAccessError
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // Only the rows the engine of the voice shows
    public IReadOnlyList<SettingSearchEntry> SearchEntries => SettingText.Entries("audio",
        ("microphone", ["inputDevice", "inputVolume", "noiseSuppression",
            "echoCancellation", "autoGainControl", "voiceGate", "testMicrophone", "inputLevel",
            "voiceThreshold", "hearMyself", "voiceDetection", "adaptiveThreshold"]),
        ("output", ["outputDevice", "outputVolume"]),
        ("transfer", ["fec", "voiceDtx", "audioNack", "voiceBuffer"]),
        ("sounds", ["soundsEnabled", "soundsVolume", "soundPack", "soundEvents"]),
        ("attenuation", Attenuation?.IsSystemSupported == true
            ? ["attenuationMedia", "attenuationUiSounds", "attenuationSystem", "attenuationExcludedApps"]
            : ["attenuationMedia", "attenuationUiSounds"]));

    /// <summary>How the sound goes over a lossy network; null where the application does not set it.</summary>
    public MediaTransferVM? Transfer { get; }

    /// <summary>Sounds made quieter while someone speaks; null where the application has no such service.</summary>
    public AttenuationVM? Attenuation { get; }

    public ObservableCollection<AudioInputDeviceItem> InputDevices { get; } = new();

    public AudioInputDeviceItem? SelectedInputDevice
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ObservableCollection<AudioInputDeviceItem> OutputDevices { get; } = new();

    public AudioInputDeviceItem? SelectedOutputDevice
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    private (string Id, string Name)? _savedOutputDevice;
    public double MinOutputVolumePercent => AudioSettings.MinOutputVolume * 100;
    public double MaxOutputVolumePercent => AudioSettings.MaxOutputVolume * 100;

    public double OutputVolumePercent
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = 100;

    public double MinInputVolumePercent => AudioSettings.MinInputVolume * 100;
    public double MaxInputVolumePercent => AudioSettings.MaxInputVolume * 100;

    public double InputVolumePercent
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = 100;

    /// <summary>The levels of noise suppression this platform runs.</summary>
    public IReadOnlyList<NoiseSuppressionItem> NoiseSuppressionChoices { get; }

    public NoiseSuppressionItem? SelectedNoiseSuppression
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsEchoCancellationEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    public bool IsAutoGainControlEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    public bool IsVoiceGateEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    public bool IsVoiceDetectionEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsAdaptiveThresholdEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public double MinVoiceGateThresholdDb => AudioSettings.MinVoiceGateThresholdDb;
    public double MaxVoiceGateThresholdDb => AudioSettings.MaxVoiceGateThresholdDb;

    public double VoiceGateThresholdDb
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = -32;

    public bool AreSoundsEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    public double MinSoundsVolumePercent => AudioSettings.MinSoundsVolume * 100;
    public double MaxSoundsVolumePercent => AudioSettings.MaxSoundsVolume * 100;

    public double SoundsVolumePercent
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    } = 70;

    public ObservableCollection<SoundPackItem> SoundPacks { get; } = new();

    public SoundPackItem? SelectedSoundPack
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Every interface sound, to listen to and to switch off one by one.
    /// </summary>
    public IReadOnlyList<SoundItemVM> Sounds { get; }

    /// <summary>
    /// The folder the user puts sound packs into.
    /// </summary>
    public string SoundPacksDirectory => _soundPackCatalog.Directory;

    /// <summary>
    /// Whether the voice gate would send what the microphone test hears right now.
    /// </summary>
    public bool IsVoiceDetected
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsTestRunning
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(TestButtonText));
        }
    }

    public string TestButtonText => IsTestRunning ? Strings.Get("settings.audio.test.stop") : Strings.Get("settings.audio.test.start");

    /// <summary>
    /// Peak level from 0 to 1 on a decibel scale.
    /// </summary>
    public double InputLevel
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsLoopbackEnabled
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public string? TestError
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> ToggleTestCommand { get; init; }
    public ReactiveCommand<RxVoid, RxVoid> RequestDeviceAccessCommand { get; init; }
    public ReactiveCommand<RxVoid, RxVoid> LoadCommand { get; init; }

    private readonly IAudioService _audioService;
    private readonly IMicrophoneTester _microphoneTester;
    private readonly ISoundService _soundService;
    private readonly ISoundPackCatalog _soundPackCatalog;
    private readonly CompositeDisposable _disposables = new();

    // The chosen device as saved. Saves read it instead of SelectedInputDevice, which the combo box
    // briefly resets to null while the device list is rebuilt.
    private (string Id, string Name)? _savedInputDevice;

    // The chosen pack as saved, for the same reason as the device
    private string? _savedSoundPack;

    private SoundEvent? _lastVolumePreview;

    // The level as saved: a platform that runs fewer levels shows the nearest one, which is saved only when
    // the user picks it
    private NoiseSuppressionLevel _savedNoiseSuppression = NoiseSuppressionLevel.Moderate;

    // Set by a change of the pack, so that the save that follows lets the user hear it
    private bool _isSoundPackPreviewPending;

    // Set while the view model changes its own properties, so that only user changes get saved
    private bool _isUpdating = true;

    public AudioControlVM(IAudioService audioService, IMicrophoneTester microphoneTester, ISoundService soundService,
        ISoundPackCatalog soundPackCatalog, IAttenuationService? attenuation = null, MediaTransferVM? transfer = null)
    {
        Transfer = transfer;

        if (attenuation != null)
        {
            Attenuation = new AttenuationVM(attenuation);
            _ = LoadAttenuationAsync(Attenuation);
        }

        _soundPackCatalog = soundPackCatalog;

        // Not disposed with the rest: a late toggle of an item would throw on it
        var soundToggles = new Subject<RxVoid>();
        Sounds = SoundDisplayOrder
            .Select(soundEvent => new SoundItemVM(soundEvent,
                Strings.Get($"settings.audio.sound.{SoundFiles.GetName(soundEvent)}"), soundService,
                () => soundToggles.OnNext(RxVoid.Default)))
            .ToArray();
        _soundService = soundService;
        _audioService = audioService;
        _microphoneTester = microphoneTester;

        Capabilities = IsVoiceEnabled ? audioService.Capabilities : AudioCapabilities.Full;
        NoiseSuppressionChoices = CreateNoiseSuppressionChoices(Capabilities.NoiseSuppressionLevels);
        SelectedNoiseSuppression = FindNoiseSuppression(_savedNoiseSuppression);

        LoadCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        ToggleTestCommand = ReactiveCommand.Create(ToggleTest, Observable.Return(IsVoiceEnabled));
        RequestDeviceAccessCommand = ReactiveCommand.CreateFromTask(RequestDeviceAccessAsync, Observable.Return(IsVoiceEnabled));

        ObserveSettingsChanges(soundToggles);
        if (IsVoiceEnabled)
            ObserveMicrophoneTest();

        _audioService.InputDevicesChanged += OnInputDevicesChanged;
        _audioService.OutputDevicesChanged += OnOutputDevicesChanged;
        _microphoneTester.LevelChanged += OnInputLevelChanged;
        _microphoneTester.GateChanged += OnTestGateChanged;
        _microphoneTester.Failed += OnTestFailed;
    }

    private IObservable<RxVoid> WatchUserChanges<T>(string propertyName, Func<AudioControlVM, T> read) =>
        this.WatchProperty(propertyName, read)
            .Where(_ => !_isUpdating)
            .Select(_ => RxVoid.Default);

    private void ObserveSettingsChanges(IObservable<RxVoid> soundToggles)
    {
        var deviceChanges = this.WatchProperty(nameof(SelectedInputDevice), x => x.SelectedInputDevice)
            .Where(item => item != null && !_isUpdating)
            .Do(item => _savedInputDevice = item!.Device == null ? null : (item.Device.Id, item.Device.Name))
            .Select(_ => RxVoid.Default);

        var outputChanges = this.WatchProperty(nameof(SelectedOutputDevice), x => x.SelectedOutputDevice)
            .Where(item => item != null && !_isUpdating)
            .Do(item => _savedOutputDevice = item!.Device == null ? null : (item.Device.Id, item.Device.Name))
            .Select(_ => RxVoid.Default);

        var outputVolumeChanges = WatchUserChanges(nameof(OutputVolumePercent), x => x.OutputVolumePercent)
            .Throttle(SettingsSaveDelay);

        var volumeChanges = WatchUserChanges(nameof(InputVolumePercent), x => x.InputVolumePercent)
            .Throttle(SettingsSaveDelay);

        var gateChanges = WatchUserChanges(nameof(IsVoiceGateEnabled), x => x.IsVoiceGateEnabled);

        var voiceDetectionChanges = WatchUserChanges(nameof(IsVoiceDetectionEnabled), x => x.IsVoiceDetectionEnabled);

        var adaptiveThresholdChanges = WatchUserChanges(nameof(IsAdaptiveThresholdEnabled), x => x.IsAdaptiveThresholdEnabled);

        var thresholdChanges = WatchUserChanges(nameof(VoiceGateThresholdDb), x => x.VoiceGateThresholdDb)
            .Throttle(SettingsSaveDelay);

        var noiseSuppressionChanges = this.WatchProperty(nameof(SelectedNoiseSuppression), x => x.SelectedNoiseSuppression)
            .Where(item => item != null && !_isUpdating)
            .Do(item => _savedNoiseSuppression = item!.Level)
            .Select(_ => RxVoid.Default);

        var echoCancellationChanges = WatchUserChanges(nameof(IsEchoCancellationEnabled), x => x.IsEchoCancellationEnabled);

        var autoGainControlChanges = WatchUserChanges(nameof(IsAutoGainControlEnabled), x => x.IsAutoGainControlEnabled);

        var soundsEnabledChanges = WatchUserChanges(nameof(AreSoundsEnabled), x => x.AreSoundsEnabled);

        var soundsVolumeChanges = WatchUserChanges(nameof(SoundsVolumePercent), x => x.SoundsVolumePercent)
            .Throttle(SettingsSaveDelay);

        var soundPackChanges = this.WatchProperty(nameof(SelectedSoundPack), x => x.SelectedSoundPack)
            .Where(item => item != null && !_isUpdating && item.Name != _savedSoundPack)
            .Do(item =>
            {
                _savedSoundPack = item!.Name;
                _isSoundPackPreviewPending = true;
            })
            .Select(_ => RxVoid.Default);

        // Each save writes the whole tab, one save at a time
        _disposables.Add(Observable.Merge(deviceChanges, outputChanges, outputVolumeChanges, volumeChanges, noiseSuppressionChanges,
                echoCancellationChanges, autoGainControlChanges, gateChanges, voiceDetectionChanges,
                adaptiveThresholdChanges, thresholdChanges, soundsEnabledChanges, soundsVolumeChanges,
                soundPackChanges, soundToggles.Where(_ => !_isUpdating))
            .Select(_ => Observable.FromAsync(SaveAsync))
            .Concat()
            .Subscribe());

        // Lets the user hear the volume they stopped at, without waiting for the save
        _disposables.Add(soundsVolumeChanges
            .Subscribe(_ =>
            {
                _soundService.Volume = (float)(SoundsVolumePercent / 100);
                _soundService.Preview(NextVolumePreview());
            }));
    }

    private void ObserveMicrophoneTest()
    {
        // Device and processing changes restart the test immediately, without waiting for a save.
        var deviceChanges = WatchUserChanges(nameof(SelectedInputDevice), x => x.SelectedInputDevice)
            .Where(_ => SelectedInputDevice != null);
        _disposables.Add(Observable.Merge(deviceChanges,
                WatchUserChanges(nameof(SelectedNoiseSuppression), x => x.SelectedNoiseSuppression)
                    .Where(_ => SelectedNoiseSuppression != null),
                WatchUserChanges(nameof(IsEchoCancellationEnabled), x => x.IsEchoCancellationEnabled),
                WatchUserChanges(nameof(IsAutoGainControlEnabled), x => x.IsAutoGainControlEnabled))
            .Where(_ => IsTestRunning)
            .Subscribe(_ => StartTest()));

        // The gate of the test decides as the one of a call, with the same options
        _disposables.Add(this.WatchProperties(nameof(IsVoiceGateEnabled), nameof(VoiceGateThresholdDb),
                nameof(IsVoiceDetectionEnabled), nameof(IsAdaptiveThresholdEnabled))
            .Subscribe(_ => _microphoneTester.SetVoiceGate(TestVoiceGate)));

        _disposables.Add(this.WatchProperty(nameof(InputVolumePercent), x => x.InputVolumePercent)
            .Subscribe(percent => _microphoneTester.SetVolume(percent / 100)));

        _disposables.Add(this.WatchProperty(nameof(IsLoopbackEnabled), x => x.IsLoopbackEnabled)
            .Subscribe(_microphoneTester.SetLoopbackEnabled));

        _disposables.Add(this.WatchProperties(nameof(IsVoiceGateEnabled), nameof(IsTestRunning))
            .Subscribe(_ => ResetVoiceDetected()));
    }

    /// <summary>
    /// A random sound to try the volume on, never the one that was played just before.
    /// </summary>
    private SoundEvent NextVolumePreview()
    {
        var events = Enum.GetValues<SoundEvent>();
        SoundEvent next;
        do
        {
            next = events[Random.Shared.Next(events.Length)];
        } while (next == _lastVolumePreview);

        _lastVolumePreview = next;
        return next;
    }

    private async Task SaveAsync()
    {
        var settings = ToSettings();
        if (!IsVoiceEnabled)
        {
            // Interface sounds remain editable without changing the unavailable microphone settings.
            var saved = await _audioService.GetSettingsAsync();
            CopySoundSettings(settings, saved);
            settings = saved;
        }
        await _audioService.SaveSettingsAsync(settings);

        if (!_isSoundPackPreviewPending)
            return;

        _isSoundPackPreviewPending = false;
        _soundService.Preview(SoundEvent.Message);
    }

    /// <summary>
    /// Looks the installed packs up again, for the ones the user added while the settings are open.
    /// </summary>
    public void RefreshSoundPacks()
    {
        var packs = _soundPackCatalog.GetPacks();

        // Rebuilding resets the selection of the combo box, so an unchanged list is left alone
        if (SoundPacks.Count > 0 && SoundPacks.Skip(1).Select(item => item.Name).SequenceEqual(packs))
            return;

        var wasUpdating = _isUpdating;
        _isUpdating = true;

        SoundPacks.Clear();
        SoundPacks.Add(new SoundPackItem(null, Strings.Get("settings.audio.soundPack.builtIn")));

        foreach (var pack in packs)
            SoundPacks.Add(new SoundPackItem(pack, pack));

        // A pack that was removed plays the built-in sounds, which is what the first item is
        SelectedSoundPack = SoundPacks.FirstOrDefault(item => item.Name == _savedSoundPack) ?? SoundPacks[0];

        _isUpdating = wasUpdating;
    }

    private void ToggleTest()
    {
        if (IsTestRunning)
        {
            _microphoneTester.Stop();
            IsTestRunning = false;
            InputLevel = 0;
            return;
        }

        StartTest();
    }

    private void StartTest()
    {
        if (!IsVoiceEnabled)
            return;

        TestError = DescribeTestError(_microphoneTester.Start(SelectedInputDevice?.Device?.Id,
            InputVolumePercent / 100, IsLoopbackEnabled, NoiseSuppression, TestVoiceGate, IsEchoCancellationEnabled,
            IsAutoGainControlEnabled));
        IsTestRunning = TestError == null;
        InputLevel = 0;
    }

    private static string? DescribeTestError(MicrophoneTestError? error) => error switch
    {
        null => null,
        MicrophoneTestError.DeviceNotConnected => Strings.Get("settings.audio.test.notConnected"),
        MicrophoneTestError.DeviceLinkFailed => Strings.Get("settings.audio.test.linkFailed"),
        MicrophoneTestError.DeviceOpenFailed => Strings.Get("settings.audio.test.openFailed"),
        _ => Strings.Get("settings.audio.test.unexpected")
    };

    // The latest level the tester has reported, and whether a post to show it is still pending.
    // The tester reports far more often than the meter is drawn: the levels in between are dropped
    // rather than queued one post each on the UI thread
    private double _reportedLevel;
    private int _isLevelPosted;

    private void OnInputLevelChanged(double level)
    {
        Interlocked.Exchange(ref _reportedLevel, level);
        if (Interlocked.Exchange(ref _isLevelPosted, 1) == 1)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _isLevelPosted, 0);
            if (IsTestRunning)
                InputLevel = Interlocked.CompareExchange(ref _reportedLevel, 0, 0);
        }, DispatcherPriority.Render);
    }

    private void OnTestGateChanged(bool isOpen)
    {
        Dispatcher.UIThread.Post(() => IsVoiceDetected = isOpen && IsVoiceGateEnabled && IsTestRunning);
    }

    // Desktop calls and the test use the same GStreamer microphone processing.
    private VoiceGateOptions? TestVoiceGate => IsVoiceGateEnabled
        ? new VoiceGateOptions(VoiceGateThresholdDb, IsVoiceDetectionEnabled, IsAdaptiveThresholdEnabled)
        : null;

    private void ResetVoiceDetected()
    {
        IsVoiceDetected = false;
    }

    private void OnTestFailed(string error)
    {
        var devices = _audioService.GetInputDevices();

        Dispatcher.UIThread.Post(() =>
        {
            var deviceId = SelectedInputDevice?.Device?.Id;

            // Backends report an unplugged device in their own words, e.g. "target not found"
            var isDisconnected = deviceId != null && devices.All(d => d.Id != deviceId);

            IsTestRunning = false;
            InputLevel = 0;
            TestError = isDisconnected
                ? Strings.Get("settings.audio.test.disconnected")
                : Strings.Format("settings.audio.test.failed", ("reason", error));
        });
    }

    private async Task LoadAsync()
    {
        _isUpdating = true;

        var settings = await _audioService.GetSettingsAsync();
        Apply(settings);
        RefreshSoundPacks();

        // The first call starts the device monitor, which may take a while to reach the sound server;
        // the second one reads what it has found. Both in one trip off the UI thread
        var (inputs, outputs) = IsVoiceEnabled
            ? await Task.Run(() => (_audioService.GetInputDevices(), _audioService.GetOutputDevices()))
            : ([], []);
        RebuildInputDevices(inputs);
        RebuildOutputDevices(outputs);
        if (IsVoiceEnabled)
            IsDeviceAccessNeeded = _audioService.IsDeviceAccessNeeded;

        _isUpdating = false;
    }

    private async Task RequestDeviceAccessAsync()
    {
        DeviceAccessError = await _audioService.RequestDeviceAccessAsync();
        IsDeviceAccessNeeded = _audioService.IsDeviceAccessNeeded;
    }

    private static IReadOnlyList<NoiseSuppressionItem> CreateNoiseSuppressionChoices(IReadOnlyList<NoiseSuppressionLevel> levels)
    {
        // A platform with one level only, as the browser with its own suppressor, has it on or off
        var isSwitch = levels.Count == 2;

        return levels.Select(level => new NoiseSuppressionItem(level, isSwitch && level != NoiseSuppressionLevel.Off
                ? Strings.Get("settings.audio.noiseSuppression.on")
                : Strings.Get($"settings.audio.noiseSuppression.{NoiseSuppressionKey(level)}")))
            .ToArray();
    }

    private static string NoiseSuppressionKey(NoiseSuppressionLevel level) => level switch
    {
        NoiseSuppressionLevel.Off => "off",
        NoiseSuppressionLevel.Low => "low",
        NoiseSuppressionLevel.Moderate => "moderate",
        NoiseSuppressionLevel.High => "high",
        NoiseSuppressionLevel.VeryHigh => "veryHigh",
        NoiseSuppressionLevel.Neural => "neural",
        NoiseSuppressionLevel.NeuralAndWebRtc => "neuralAndWebRtc",
        _ => "moderate"
    };

    private NoiseSuppressionItem FindNoiseSuppression(NoiseSuppressionLevel saved)
    {
        var level = Capabilities.Resolve(saved);
        return NoiseSuppressionChoices.First(item => item.Level == level);
    }

    private void Apply(AudioSettings settings)
    {
        _savedInputDevice = settings.InputDeviceId == null
            ? null
            : (settings.InputDeviceId, settings.InputDeviceName ?? settings.InputDeviceId);
        _savedOutputDevice = settings.OutputDeviceId == null ? null
            : (settings.OutputDeviceId, settings.OutputDeviceName ?? settings.OutputDeviceId);
        OutputVolumePercent = settings.OutputVolume * 100;
        InputVolumePercent = settings.InputVolume * 100;
        IsVoiceGateEnabled = settings.IsVoiceGateEnabled;
        VoiceGateThresholdDb = settings.VoiceGateThresholdDb;
        IsVoiceDetectionEnabled = settings.IsVoiceDetectionEnabled;
        IsAdaptiveThresholdEnabled = settings.IsAdaptiveThresholdEnabled;
        _savedNoiseSuppression = settings.NoiseSuppression;
        SelectedNoiseSuppression = FindNoiseSuppression(settings.NoiseSuppression);
        IsEchoCancellationEnabled = settings.IsEchoCancellationEnabled;
        IsAutoGainControlEnabled = settings.IsAutoGainControlEnabled;
        AreSoundsEnabled = settings.AreSoundsEnabled;
        SoundsVolumePercent = settings.SoundsVolume * 100;
        _savedSoundPack = settings.SoundPack;
        foreach (var sound in Sounds)
            sound.IsEnabled = !settings.DisabledSounds.Contains(SoundFiles.GetName(sound.Event));
    }

    private void OnInputDevicesChanged()
    {
        var devices = _audioService.GetInputDevices();
        var isAccessNeeded = _audioService.IsDeviceAccessNeeded;

        Dispatcher.UIThread.Post(() =>
        {
            var wasUpdating = _isUpdating;
            _isUpdating = true;

            IsDeviceAccessNeeded = isAccessNeeded;
            if (!isAccessNeeded)
                DeviceAccessError = null;
            RebuildInputDevices(devices);

            _isUpdating = wasUpdating;
        });
    }

    private void RebuildInputDevices(IReadOnlyList<AudioDeviceInfo> devices) =>
        SelectedInputDevice = RebuildDevices(InputDevices, devices, _savedInputDevice);

    private void OnOutputDevicesChanged()
    {
        var devices = _audioService.GetOutputDevices();

        Dispatcher.UIThread.Post(() =>
        {
            var wasUpdating = _isUpdating;
            _isUpdating = true;

            RebuildOutputDevices(devices);

            _isUpdating = wasUpdating;
        });
    }

    private void RebuildOutputDevices(IReadOnlyList<AudioDeviceInfo> devices) =>
        SelectedOutputDevice = RebuildDevices(OutputDevices, devices, _savedOutputDevice);

    // Fills a device list, the system default first, and gives the item of the saved device
    private static AudioInputDeviceItem RebuildDevices(ObservableCollection<AudioInputDeviceItem> items,
        IReadOnlyList<AudioDeviceInfo> devices, (string Id, string Name)? saved)
    {
        var defaultDevice = devices.FirstOrDefault(d => d.IsDefault);

        items.Clear();

        var systemDefault = new AudioInputDeviceItem(null,
            defaultDevice == null
                ? Strings.Get("settings.audio.device.systemDefault")
                : Strings.Format("settings.audio.device.systemDefaultNamed", ("device", defaultDevice.Name)), true);
        items.Add(systemDefault);

        foreach (var device in devices)
            items.Add(new AudioInputDeviceItem(device, device.Name, true));

        if (saved is not { } savedDevice)
            return systemDefault;

        var (savedId, savedName) = savedDevice;

        var selected = items.FirstOrDefault(i => i.Device?.Id == savedId)
                       ?? items.FirstOrDefault(i => i.Device?.Name == savedName);
        if (selected != null)
            return selected;

        // Keep the choice visible while the device is unplugged instead of silently switching
        // to another one
        selected = new AudioInputDeviceItem(new AudioDeviceInfo(savedId, savedName, false),
            Strings.Format("settings.audio.device.disconnected", ("device", savedName)), false);
        items.Add(selected);
        return selected;
    }

    // What runs now: the saved level, or the nearest one this platform has
    private NoiseSuppressionLevel NoiseSuppression => SelectedNoiseSuppression?.Level ?? Capabilities.Resolve(_savedNoiseSuppression);

    private AudioSettings ToSettings() => new()
    {
        OutputVolume = OutputVolumePercent / 100,
        OutputDeviceId = _savedOutputDevice?.Id,
        OutputDeviceName = _savedOutputDevice?.Name,
        InputDeviceId = _savedInputDevice?.Id,
        InputDeviceName = _savedInputDevice?.Name,
        InputVolume = InputVolumePercent / 100,
        IsVoiceGateEnabled = IsVoiceGateEnabled,
        VoiceGateThresholdDb = VoiceGateThresholdDb,
        IsVoiceDetectionEnabled = IsVoiceDetectionEnabled,
        IsAdaptiveThresholdEnabled = IsAdaptiveThresholdEnabled,
        NoiseSuppression = _savedNoiseSuppression,
        IsEchoCancellationEnabled = IsEchoCancellationEnabled,
        IsAutoGainControlEnabled = IsAutoGainControlEnabled,
        AreSoundsEnabled = AreSoundsEnabled,
        SoundsVolume = SoundsVolumePercent / 100,
        SoundPack = _savedSoundPack,
        DisabledSounds = Sounds.Where(sound => !sound.IsEnabled).Select(sound => SoundFiles.GetName(sound.Event)).ToArray()
    };

    public async Task ResetAllAsync()
    {
        var defaults = new AudioSettings();
        if (!IsVoiceEnabled)
        {
            var saved = await _audioService.GetSettingsAsync();
            CopySoundSettings(defaults, saved);
            defaults = saved;
        }
        await _audioService.SaveSettingsAsync(defaults);
        if (Transfer != null)
            await Transfer.ResetAudioAsync();
        await LoadAsync();
    }

    private static void CopySoundSettings(AudioSettings source, AudioSettings target)
    {
        target.AreSoundsEnabled = source.AreSoundsEnabled;
        target.SoundsVolume = source.SoundsVolume;
        target.SoundPack = source.SoundPack;
        target.DisabledSounds = source.DisabledSounds;
    }

    private static async Task LoadAttenuationAsync(AttenuationVM attenuation)
    {
        try
        {
            await attenuation.LoadAsync();
        }
        catch (Exception)
        {
            // The defaults stay shown; the stored settings still apply
        }
    }

    public void Dispose()
    {
        Attenuation?.Dispose();
        _microphoneTester.LevelChanged -= OnInputLevelChanged;
        _microphoneTester.GateChanged -= OnTestGateChanged;
        _microphoneTester.Failed -= OnTestFailed;
        _microphoneTester.Stop();

        _audioService.InputDevicesChanged -= OnInputDevicesChanged;
        _audioService.OutputDevicesChanged -= OnOutputDevicesChanged;
        _disposables.Dispose();
    }
}
