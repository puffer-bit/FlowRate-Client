using System;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Services;
using ReactiveUI;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// What our screen and our camera share: only one start, stop or switch at a time, whether each can be
/// started on this device at all (and why not), and so whether their buttons do anything right now.
/// </summary>
public sealed partial class HybridBroadcastGate : ReactiveObject
{
    private readonly HybridSessionContext _context;
    private readonly IHybridSession _session;
    private readonly IMediaCapabilities _mediaCapabilities;
    private readonly bool _hasCamera;
    private readonly bool _hasScreenCapture;
    private readonly SemaphoreSlim _change = new(1, 1);

    private int _blocksVersion;

    // Why this device can't send them, whatever the server
    private string? _screenDeviceBlock;
    private string? _cameraDeviceBlock;

    // What is being sent, handed in by the session whenever it changes
    private bool _isScreenOn;
    private bool _isCameraOn;

    /// <summary>A start, stop or switch is under way.</summary>
    public bool IsBusy
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Why a screen can't be shared now: this device can't, or the server is away; null when it can.</summary>
    public string? ScreenBlockText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>Why a camera can't be sent now: this device can't, or the server is away; null when it can.</summary>
    public string? CameraBlockText
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    // A picture that is being sent can always be stopped

    public bool CanToggleScreen
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    public bool CanToggleCamera
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    } = true;

    /// <summary>
    /// The camera, not the screen, was sent last: the single broadcast button of the status bar shows and runs
    /// the camera's command then, the screen's otherwise.
    /// </summary>
    public bool LastWasCamera
    {
        get;
        private set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            UpdateCanToggle();
        }
    }

    public HybridBroadcastGate(HybridSessionContext context, IHybridSession session, IMediaCapabilities mediaCapabilities,
        bool hasCamera, bool hasScreenCapture)
    {
        _context = context;
        _session = session;
        _mediaCapabilities = mediaCapabilities;
        _hasCamera = hasCamera;
        _hasScreenCapture = hasScreenCapture;
    }

    /// <summary>Tells the gate what is being sent now, since a running picture can always be stopped.</summary>
    public void SetBroadcastState(bool isScreenOn, bool isCameraOn)
    {
        _isScreenOn = isScreenOn;
        _isCameraOn = isCameraOn;
        UpdateCanToggle();
    }

    /// <summary>Remembers which of the two was sent last; called by HybridMyScreenVM and HybridMyCameraVM.</summary>
    public void NoteLastBroadcast(bool isCamera) => LastWasCamera = isCamera;

    /// <summary>Starts, stops or switches a screen or a camera, unless another such change is already running.</summary>
    public async Task RunAsync(Func<Task> change)
    {
        if (!await _change.WaitAsync(0))
            return;

        IsBusy = true;
        UpdateCanToggle();

        try
        {
            await change();
        }
        finally
        {
            IsBusy = false;
            UpdateCanToggle();
            _change.Release();
        }
    }

    /// <summary>
    /// Whether a button may run now: the session lets us send video and the given property of the gate allows it.
    /// The commands of our screen and our camera are built on it.
    /// </summary>
    public IObservable<bool> Allows(string property, Func<HybridBroadcastGate, bool> read) =>
        CanShareVideo().CombineLatest(this.WatchProperty(property, read), (allowed, can) => allowed && can);

    /// <summary>We are connected, admitted and allowed to send video.</summary>
    public IObservable<bool> CanShareVideo() =>
        _context.WatchProperties(nameof(HybridSessionContext.IsTransportConnected),
                nameof(HybridSessionContext.IsAdmitted), nameof(HybridSessionContext.CanShareVideo))
            .Select(c => c.IsTransportConnected && c.IsAdmitted && c.CanShareVideo)
            .DistinctUntilChanged();

    /// <summary>What is being sent can be changed: it takes the server too.</summary>
    public IObservable<bool> CanChangeVideo() =>
        CanShareVideo().CombineLatest(_context.WatchProperty(nameof(HybridSessionContext.IsServerAway), c => c.IsServerAway),
            (allowed, away) => allowed && !away);

    public static VideoSettings SettingsOf(MediaSourceType source) =>
        source == MediaSourceType.Camera ? VideoSettings.Current.ForCamera() : VideoSettings.Current;

    /// <summary>The codec a screen or a camera is sent in until the user picks one.</summary>
    public VideoCodec AutomaticCodec(MediaSourceType source) =>
        _session.GetSendCodec(source, new ScreenShareSettings());

    // Listing the encoders is slow, so it happens off the UI thread and only the latest answer is kept
    private ValueTask UpdateBlocks()
    {
        var version = Interlocked.Increment(ref _blocksVersion);

        _ = Task.Run(() =>
        {
            var screen = BlockText(MediaSourceType.Screen);
            var camera = BlockText(MediaSourceType.Camera);

            Dispatcher.UIThread.Post(() =>
            {
                if (_context.IsClosed || version != Volatile.Read(ref _blocksVersion))
                    return;

                _screenDeviceBlock = screen;
                _cameraDeviceBlock = camera;
                ShowBlocks();
            });
        });

        return ValueTask.CompletedTask;
    }

    private void ShowBlocks()
    {
        var away = _context.IsServerAway ? Strings.Get("hybrid.serverAway.action") : null;
        ScreenBlockText = _screenDeviceBlock ?? away;
        CameraBlockText = _cameraDeviceBlock ?? away;
        UpdateCanToggle();
    }

    // With a choice of codecs one that works is enough: the dialog explains the others
    private string? BlockText(MediaSourceType source)
    {
        if (source == MediaSourceType.Camera ? !_hasCamera : !_hasScreenCapture)
            return Strings.Get(source == MediaSourceType.Camera ? "media.block.noCamera" : "media.block.noScreenCapture");

        var settings = SettingsOf(source);

        if (_session.CanChooseStreamSettings && VideoSending.Codecs(source)
                .Any(codec => _mediaCapabilities.GetSendBlock(codec, settings) == VideoSendBlock.None))
            return null;

        var automatic = AutomaticCodec(source);
        return MediaBlockMessages.Get(_mediaCapabilities.GetSendBlock(automatic, settings), automatic);
    }

    private void UpdateCanToggle()
    {
        CanToggleScreen = !IsBusy && (_isScreenOn || ScreenBlockText == null);
        CanToggleCamera = !IsBusy && (_isCameraOn || CameraBlockText == null);
    }
}
