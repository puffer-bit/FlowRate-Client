using System;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Core.Media;
using Client.LibWebRTC.Transport;

namespace Client.Browser.Platform.Media;

/// <summary>A screen, window or tab the user picked in the dialog of the browser, see wwwroot/media/capture.js.</summary>
/// <param name="Id">The capture in the page.</param>
/// <param name="Width">The size the browser reported at the pick, 0 when it did not.</param>
internal sealed record BrowserScreenVideoInput(string Id, int Width, int Height, bool HasAudio) : VideoInput;

/// <summary>The sound the user shared with <see cref="BrowserScreenVideoInput"/> in the same dialog.</summary>
internal sealed record BrowserScreenAudioInput(string Id) : AudioInput;

/// <summary>
/// The imports of wwwroot/media/capture.js: the dialog of the browser that picks what to show, and the capture it
/// gives, which the browser encodes itself.
/// </summary>
internal static partial class BrowserCapture
{
    public const string ModuleName = "flowrate-capture";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../media/capture.js";

    /// <summary>The browser ended a capture itself, from its own sharing bar or as a camera went away; by its id.</summary>
    public static event Action<string>? Ended;

    /// <summary>A camera could not be opened: its id and why.</summary>
    public static event Action<string, string>? Failed;

    /// <summary>The cameras the browser lists changed, as JSON <c>[{ id, name }]</c>.</summary>
    public static event Action<string>? CamerasChanged;

    /// <summary>The cameras as the browser last listed them, as JSON.</summary>
    public static string Cameras { get; private set; } = "[]";

    /// <summary>Loads the module before peer.js, which takes the tracks from it.</summary>
    public static async Task LoadAsync()
    {
        await JSHost.ImportAsync(ModuleName, ModuleUrl);
        OnEndedJs(id => Ended?.Invoke(id));
        OnFailedJs((id, message) => Failed?.Invoke(id, message));
        WatchCamerasJs(json =>
        {
            Cameras = json;
            CamerasChanged?.Invoke(json);
        });
    }

    public static bool CanPick => CanPickJs();

    /// <summary>The MIME type of a codec, as RTCRtpSender names it.</summary>
    public static string MimeTypeOf(VideoCodec codec) => "video/" + codec switch
    {
        VideoCodec.H264 => "H264",
        VideoCodec.VP8 => "VP8",
        VideoCodec.VP9 => "VP9",
        VideoCodec.AV1 => "AV1",
        _ => codec.ToString()
    };

    [JSImport("onEnded", ModuleName)]
    private static partial void OnEndedJs([JSMarshalAs<JSType.Function<JSType.String>>] Action<string> callback);

    [JSImport("onFailed", ModuleName)]
    private static partial void OnFailedJs(
        [JSMarshalAs<JSType.Function<JSType.String, JSType.String>>] Action<string, string> callback);

    [JSImport("watchCameras", ModuleName)]
    private static partial void WatchCamerasJs([JSMarshalAs<JSType.Function<JSType.String>>] Action<string> callback);

    [JSImport("openCamera", ModuleName)]
    public static partial string OpenCameraJs(string deviceId, int maxHeight, int framerate);

    [JSImport("closeCapture", ModuleName)]
    public static partial void CloseCaptureJs(string id);

    [JSImport("canPick", ModuleName)]
    private static partial bool CanPickJs();

    [JSImport("pick", ModuleName)]
    public static partial Task<string?> PickJs();

    [JSImport("close", ModuleName)]
    public static partial void CloseJs();

    [JSImport("videoTrack", ModuleName)]
    public static partial JSObject? VideoTrackJs(string id);

    [JSImport("configure", ModuleName)]
    public static partial Task<bool> ConfigureJs(string id, int maxHeight, int framerate, bool isMotion);

    [JSImport("setAudioEnabled", ModuleName)]
    public static partial void SetAudioEnabledJs(string id, bool isEnabled);

    [JSImport("preview", ModuleName)]
    public static partial JSObject? PreviewJs(string id);

    [JSImport("sizeOf", ModuleName)]
    public static partial string SizeOfJs(JSObject element);

    [JSImport("watchSize", ModuleName)]
    public static partial void WatchSizeJs(JSObject element, [JSMarshalAs<JSType.Function<JSType.String>>] Action<string> callback);

    [JSImport("removePreview", ModuleName)]
    public static partial void RemovePreviewJs(JSObject element);
}

/// <summary>
/// The dialog of the browser in place of the one of the system: the user picks a screen, a window or a tab there,
/// and its sound with it.
/// </summary>
internal sealed class BrowserScreenCast : IScreenCastClient
{
    private string? _id;
    private bool _isDisposed;

    public BrowserScreenCast() => BrowserCapture.Ended += OnEnded;

    public event Action? Closed;

    public bool PicksAudio => true;

    public AudioInput? AudioOf(VideoInput input) =>
        input is BrowserScreenVideoInput { HasAudio: true } screen ? new BrowserScreenAudioInput(screen.Id) : null;

    public async Task<VideoInput?> SelectSourceAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (!BrowserCapture.CanPick)
            throw new ScreenCastException(ScreenCastError.PortalUnavailable, "the browser cannot capture the screen");

        _id = null;
        string? json;

        try
        {
            json = await BrowserCapture.PickJs();
        }
        catch (JSException exception)
        {
            throw new ScreenCastException(ScreenCastError.PortalFailed, exception.Message, exception);
        }

        if (json == null)
            return null;

        // Closed meanwhile with the session: the capture goes back at once
        if (_isDisposed)
        {
            BrowserCapture.CloseJs();
            throw new ObjectDisposedException(nameof(BrowserScreenCast));
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var input = new BrowserScreenVideoInput(root.GetProperty("id").GetString() ?? "",
            root.GetProperty("width").GetInt32(), root.GetProperty("height").GetInt32(), root.GetProperty("hasAudio").GetBoolean());
        _id = input.Id;
        return input;
    }

    public Task CloseAsync()
    {
        _id = null;
        BrowserCapture.CloseJs();
        return Task.CompletedTask;
    }

    // Only the capture this session picked: another session of the page may have picked its own since
    private void OnEnded(string id)
    {
        if (id != _id)
            return;

        _id = null;
        Closed?.Invoke();
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        BrowserCapture.Ended -= OnEnded;
    }
}

/// <summary>
/// A picked screen or a camera as a section sends it: the browser captures and encodes it itself, in the codec
/// peer.js prefers for the section, so nothing is pushed here and the bitrate and the keyframes stay with the browser.
/// Our own tile plays the capture in a video element of its own.
/// </summary>
internal sealed class BrowserVideoCapture : IPeerVideoCapture
{
    private readonly ScreenShareSettings _settings;
    private readonly bool _isCamera;
    private JSObject? _element;
    private BrowserVideoSurface? _surface;
    private bool _isDisposed;

    private BrowserVideoCapture(string id, bool isCamera, ScreenShareSettings settings, VideoCodec codec)
    {
        Id = id;
        _isCamera = isCamera;
        Codec = codec;
        _settings = settings with { Codec = codec };

        if (isCamera)
        {
            BrowserCapture.Failed += OnFailed;
            BrowserCapture.Ended += OnEnded;
        }

        // Made at once: the transport hands the surface out before it starts the capture
        StartPreview();
    }

    /// <summary>
    /// The picked screen, or a camera, which the browser opens at once: the section takes its track once it came,
    /// and a camera the browser refused fails the capture.
    /// </summary>
    public static IPeerVideoCapture? Create(VideoInput input, ScreenShareSettings settings, VideoCodec codec) => input switch
    {
        BrowserScreenVideoInput screen => new BrowserVideoCapture(screen.Id, false, settings, codec),
        CameraVideoInput camera => new BrowserVideoCapture(
            BrowserCapture.OpenCameraJs(camera.DeviceId, settings.ScaleHeight, settings.Framerate), true, settings, codec),
        _ => null
    };

    private void OnFailed(string id, string message)
    {
        if (id == Id && !_isDisposed)
            _failed?.Invoke(new InvalidOperationException(message));
    }

    // A camera that went away mid-share, as one unplugged
    private void OnEnded(string id) => OnFailed(id, "the camera was disconnected");

    private Action<Exception>? _failed;

    public string Id { get; }

    public VideoCodec Codec { get; }

    /// <summary>The most the encoder of the browser may send, in bit/s.</summary>
    public int MaxBitrate => _settings.EffectiveBitrateKbps * 1000;

    public int MaxFramerate => _settings.Framerate;

    public event Action<Exception>? Failed
    {
        add => _failed += value;
        remove => _failed -= value;
    }

    // The preview is the surface, and the browser encodes the pictures itself
    public event Action<RawVideoFrame>? PreviewFrameReady
    {
        add { }
        remove { }
    }

    public event Action<EncodedVideoFrame>? EncodedFrameReady
    {
        add { }
        remove { }
    }

    public string Description => $"{(_isCamera ? "getUserMedia" : "getDisplayMedia")} {Id}, encoded by the browser in {Codec}";

    public IVideoSurface? PreviewSurface => _surface;

    public bool Start()
    {
        if (_isDisposed)
            return false;

        // A camera opens on its own, its size and rate asked for already
        if (_isCamera)
            return true;

        if (BrowserCapture.VideoTrackJs(Id) is not { } track)
            return false;

        track.Dispose();

        // A share above the usual rate is about motion, one below it about sharp text
        _ = BrowserCapture.ConfigureJs(Id, _settings.IsNative ? 0 : _settings.MaxHeight, _settings.Framerate,
            _settings.Framerate > ScreenShareSettings.DefaultFramerate);
        return true;
    }

    private void StartPreview()
    {
        if (_element != null || BrowserCapture.PreviewJs(Id) is not { } element)
            return;

        _element = element;
        var surface = _surface = new BrowserVideoSurface(element);
        BrowserCapture.WatchSizeJs(element, size => SetSize(surface, size));
        SetSize(surface, BrowserCapture.SizeOfJs(element));
    }

    private static void SetSize(BrowserVideoSurface surface, string size)
    {
        var parts = size.Split('x');

        if (parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height))
            surface.SetFrameSize(width, height);
    }

    public void RequestKeyFrame(bool isUrgent = false)
    {
    }

    public void SetBitrate(int kbps)
    {
    }

    public void SetPreviewShown(bool isShown)
    {
    }

    public void SetPreviewHeight(int height)
    {
    }

    public void Push(EncodedVideoFrame frame)
    {
    }

    /// <summary>
    /// Lets go of the preview, and stops a camera; a screen goes back with the pick, see <see cref="BrowserScreenCast"/>.
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        if (_isCamera)
        {
            BrowserCapture.Failed -= OnFailed;
            BrowserCapture.Ended -= OnEnded;
            BrowserCapture.CloseCaptureJs(Id);
        }

        if (_element is { } element)
        {
            BrowserCapture.RemovePreviewJs(element);
            _surface?.Dispose();
            _element = null;
        }
    }
}

/// <summary>The sound shared with a picked screen, which the browser sends itself in its own section.</summary>
internal sealed class BrowserAudioCapture : IPeerAudioCapture
{
    private BrowserAudioCapture(string id) => Id = id;

    public static IPeerAudioCapture? Create(AudioInput input) =>
        input is BrowserScreenAudioInput screen ? new BrowserAudioCapture(screen.Id) : null;

    public string Id { get; }

    // No samples pass through .NET
    public event AudioSamplesHandler? SamplesReady
    {
        add { }
        remove { }
    }

    public bool Start() => true;

    public void SetMuted(bool isMuted) => BrowserCapture.SetAudioEnabledJs(Id, !isMuted);

    public void Push(ReadOnlySpan<short> samples, int sampleRate, int channels)
    {
    }

    public void Dispose()
    {
    }
}
