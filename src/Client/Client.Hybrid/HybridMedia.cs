using Client.Application.Ports;
using Client.LibWebRTC.Native;
using Microsoft.Extensions.Logging;

namespace Client.Hybrid;

/// <summary>
/// libwebrtc and the media engine of the host, loaded at the first join and kept until the services are disposed.
/// Without an engine the voices are mixed and dropped on a clock of their own, and only what the host makes itself
/// is sent: PCM, and pictures it encodes.
/// </summary>
internal sealed partial class HybridMedia(FlowRateHybridOptions options, IHybridMediaEngine? engine,
    ILoggerFactory loggers) : IDisposable
{
    private readonly Lock _lock = new();
    private readonly ILogger _logger = loggers.CreateLogger<HybridMedia>();
    private IVoiceAudioDevice? _voices;
    private LibWebRTCTransportFactory? _transports;
    private string? _failure;

    /// <exception cref="InvalidOperationException">The media engine or libwebrtc cannot be loaded here.</exception>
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
        if (engine == null)
        {
            if (options.PlaysAudio)
            {
                Fail("PlaysAudio needs a media engine with sound devices: AddGStreamerMedia()");
                return;
            }

            _voices = new SilentVoiceAudioDevice();
        }
        else
        {
            if (engine.Load() is { } failure)
            {
                Fail(failure);
                return;
            }

            _voices = engine.CreateVoiceDevice(options.PlaysAudio);
        }

        var transports = new LibWebRTCTransportFactory(
            new LibWebRTCRuntime(_voices, loggers.CreateLogger<LibWebRTCRuntime>()), engine?.Video, engine?.Audio,
            new NativeVideoReceiver(loggers.CreateLogger<NativeVideoReceiver>()), loggers);

        if (!transports.IsAvailable)
        {
            Fail("libwebrtc cannot be loaded: libflowrate_webrtc of FlowRate.Client.LibWebRTC is missing next to the " +
                 "executable, or does not fit this platform");
            return;
        }

        _transports = transports;
        LogLoaded(engine?.GetType().Name ?? "none", options.PlaysAudio);
    }

    private void Fail(string reason)
    {
        _failure = reason;
        LogFailed(reason);
    }

    public void Dispose()
    {
        lock (_lock)
            (_voices as IDisposable)?.Dispose();
    }

    [LoggerMessage(LogLevel.Information, "Media of the hybrid sessions loaded; engine: {Engine}, voices played aloud: {PlaysAudio}")]
    private partial void LogLoaded(string engine, bool playsAudio);

    [LoggerMessage(LogLevel.Error, "Hybrid sessions are not available: {Reason}")]
    private partial void LogFailed(string reason);
}
