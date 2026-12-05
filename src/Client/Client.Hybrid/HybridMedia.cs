using Client.Application.Ports;
using Client.GStreamer.Audio;
using Client.GStreamer.Loader;
using Client.GStreamer.Video;
using Client.LibWebRTC.Native;
using Microsoft.Extensions.Logging;

namespace Client.Hybrid;

/// <summary>
/// GStreamer and libwebrtc of the host, loaded at the first join and kept until the services are disposed.
/// </summary>
internal sealed partial class HybridMedia(FlowRateHybridOptions options, ILoggerFactory loggers) : IDisposable
{
    // Clocked like the output of a device, so that the voices are mixed at the pace they come, and dropped
    private const string SilentOutput = "fakesink name=" + VoicePlaybackSink.ElementName + " sync=true async=false";

    private readonly Lock _lock = new();
    private readonly ILogger _logger = loggers.CreateLogger<HybridMedia>();
    private GstAudioDeviceProvider? _devices;
    private GstVoiceAudioDevice? _voices;
    private LibWebRTCTransportFactory? _transports;
    private string? _failure;

    /// <exception cref="InvalidOperationException">GStreamer or libwebrtc cannot be loaded here.</exception>
    public IWebRTCTransportFactory Transports
    {
        get
        {
            lock (_lock)
            {
                if (_transports == null && _failure == null)
                    Load();

                return _transports ?? throw new InvalidOperationException(_failure);
            }
        }
    }

    private void Load()
    {
        GstNativeLibraryResolver.Register(options.UsesInstalledGStreamer);

        // A host that loaded GStreamer itself, for its own media, keeps it
        if (GstLoader.Options == null && !GstLoader.LoadGstreamer(loggers.CreateLogger<GstLoader>()))
        {
            _failure = options.UsesInstalledGStreamer
                ? "GStreamer is not installed on the system, or cannot be loaded"
                : "GStreamer cannot be loaded: reference FlowRate.Client.GStreamer.Runtime.<rid> for this platform, " +
                  "or set UsesInstalledGStreamer";
            LogFailed(_failure);
            return;
        }

        _devices = new GstAudioDeviceProvider(loggers.CreateLogger<GstAudioDeviceProvider>());
        _voices = new GstVoiceAudioDevice(_devices, loggers.CreateLogger<GstVoiceAudioDevice>())
        {
            PlaybackSink = options.PlaysAudio ? null : SilentOutput
        };

        var transports = new LibWebRTCTransportFactory(
            new LibWebRTCRuntime(_voices, loggers.CreateLogger<LibWebRTCRuntime>()),
            new GstVideoMedia(loggers), new GstAudioMedia(loggers),
            new NativeVideoReceiver(loggers.CreateLogger<NativeVideoReceiver>()), loggers);

        if (!transports.IsAvailable)
        {
            _failure = "libwebrtc cannot be loaded: libflowrate_webrtc of FlowRate.Client.LibWebRTC is missing " +
                       "next to the executable, or does not fit this platform";
            LogFailed(_failure);
            return;
        }

        _transports = transports;
        LogLoaded(options.PlaysAudio);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _voices?.Dispose();
            _devices?.Dispose();
        }
    }

    [LoggerMessage(LogLevel.Information, "Media of the hybrid sessions loaded; voices played aloud: {PlaysAudio}")]
    private partial void LogLoaded(bool playsAudio);

    [LoggerMessage(LogLevel.Error, "Hybrid sessions are not available: {Reason}")]
    private partial void LogFailed(string reason);
}
