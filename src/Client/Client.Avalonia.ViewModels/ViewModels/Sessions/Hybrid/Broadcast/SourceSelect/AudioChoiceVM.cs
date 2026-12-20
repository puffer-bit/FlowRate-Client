using System;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The sound of a screen share: on or off with what is shown, by its application, or as the browser gave it.
/// </summary>
public sealed class AudioChoiceVM : ReactiveObject
{
    private readonly IScreenCastClient? _screenCastClient;
    private readonly IAudioAppProvider? _audioApps;

    // Kept for the next share where the application is not chosen here
    private readonly string? _savedAudioAppKey;
    private readonly AudioAppOptionVM _noAudioApp = new(null, Strings.Get("source.audio.off"));

    // Keeps the list of applications current while the dialog is open
    private IDisposable? _audioAppsWatch;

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
    /// No application plays sound, so the list holds nothing to choose.
    /// </summary>
    public bool HasNoAudioApps
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Monitors are shown rather than windows; set by the dialog.</summary>
    public bool IsMonitorsMode
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(AudioHint));
        }
    }

    /// <summary>What the user picked in the system dialog; set by the dialog.</summary>
    public VideoInput? SystemInput
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(AudioHint));
        }
    }

    /// <summary>
    /// Where the sound of the share comes from, or null while it is shared silent.
    /// </summary>
    public string? AudioHint => HasPickedAudio
        ? Strings.Get(SystemInput == null ? "source.audio.browser.hint"
            : PickedAudio != null ? "source.audio.browser.on" : "source.audio.browser.off")
        : !IsAudioEnabled ? null : Strings.Get(IsMonitorsMode ? "source.audio.monitor.hint" : "source.audio.window.hint");

    /// <summary>Whether the share goes out with sound, as the settings keep it.</summary>
    public bool IsSettingEnabled => HasAudioApps ? SelectedAudioApp?.Key != null : HasPickedAudio ? PickedAudio != null : IsAudioEnabled;

    /// <summary>The application the sound is taken from, as the settings keep it.</summary>
    public string? SettingAppKey => HasAudioApps ? SelectedAudioApp?.Key : _savedAudioAppKey;

    /// <summary>The sound the browser gave with the picked source; null without it, or before the pick.</summary>
    private AudioInput? PickedAudio => HasPickedAudio && SystemInput is { } input ? _screenCastClient!.AudioOf(input) : null;

    public ReactiveCommand<RxVoid, RxVoid> EnableAudioCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> DisableAudioCommand { get; }

    /// <param name="listsScreens">The application lists the windows and the monitors itself.</param>
    public AudioChoiceVM(ScreenShareSettings settings, bool canShareAudio, bool isCameraMode, bool listsScreens,
        IScreenCastClient? screenCastClient, IAudioAppProvider? audioApps)
    {
        _screenCastClient = screenCastClient;

        HasAudioToggle = canShareAudio && listsScreens && screenCastClient == null;
        HasAudioApps = canShareAudio && audioApps != null && screenCastClient != null;
        HasPickedAudio = canShareAudio && !isCameraMode && screenCastClient?.PicksAudio == true;
        IsAudioEnabled = settings.IsAudioEnabled;
        _savedAudioAppKey = settings.AudioAppKey;

        EnableAudioCommand = ReactiveCommand.Create(() => { IsAudioEnabled = true; });
        DisableAudioCommand = ReactiveCommand.Create(() => { IsAudioEnabled = false; });

        if (!HasAudioApps)
            return;

        _audioApps = audioApps;

        // Offered until the application plays again; until then it shows by its key
        SelectedAudioApp = settings is { IsAudioEnabled: true, AudioAppKey: { } key }
            ? new AudioAppOptionVM(key, key)
            : _noAudioApp;

        _audioApps!.Changed += OnAudioAppsChanged;
        _audioAppsWatch = _audioApps.Watch();
        UpdateAudioApps();
    }

    /// <summary>Stops following the applications that play sound; the dialog is closing.</summary>
    public void Stop()
    {
        if (_audioApps == null || _audioAppsWatch == null)
            return;

        _audioApps.Changed -= OnAudioAppsChanged;
        _audioAppsWatch.Dispose();
        _audioAppsWatch = null;
    }

    /// <param name="window">The chosen window, while windows are shown.</param>
    /// <returns>Null when the share goes silent.</returns>
    public AudioInput? CreateInput(ScreenSource? window)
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

        return window is { ProcessId: not 0 } && window.ProcessId != ownProcessId
            ? new ProcessLoopbackAudioInput(window.ProcessId, IsExcluded: false)
            : null;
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
}
