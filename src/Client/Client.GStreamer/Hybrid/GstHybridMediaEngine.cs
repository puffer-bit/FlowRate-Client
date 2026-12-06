using Client.Application.Ports;
using Client.GStreamer.Audio;
using Client.GStreamer.Loader;
using Client.GStreamer.Video;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Hybrid;

/// <summary>
/// GStreamer as the media engine of the hybrid sessions of a host: the sound devices, the capture of screens and
/// cameras, <see cref="RawVideoInput"/>, and the decoded pictures of what is watched. Registered by
/// <see cref="GStreamerMediaExtensions.AddGStreamerMedia"/>.
/// </summary>
internal sealed class GstHybridMediaEngine(GStreamerMediaOptions options, ILoggerFactory loggers)
    : IHybridMediaEngine, IDisposable
{
    // Clocked like the output of a device, so that the voices are mixed at the pace they come, and dropped
    private const string SilentOutput = "fakesink name=" + VoicePlaybackSink.ElementName + " sync=true async=false";

    private readonly Lock _lock = new();
    private GstAudioDeviceProvider? _devices;
    private IVideoMedia? _video;
    private IAudioMedia? _audio;

    public IVideoMedia? Video => _video;

    public IAudioMedia? Audio => _audio;

    public string? Load()
    {
        if (!GStreamerRuntime.Load(loggers.CreateLogger<GstLoader>(), options.UsesInstalledRuntime))
            return GStreamerRuntime.Failure;

        _video = new GstVideoMedia(loggers);
        _audio = new GstAudioMedia(loggers);
        return null;
    }

    public IVoiceAudioDevice CreateVoiceDevice(bool playsAudio)
    {
        lock (_lock)
            _devices ??= new GstAudioDeviceProvider(loggers.CreateLogger<GstAudioDeviceProvider>());

        return new GstVoiceAudioDevice(_devices, loggers.CreateLogger<GstVoiceAudioDevice>())
        {
            PlaybackSink = playsAudio ? null : SilentOutput
        };
    }

    public void Dispose()
    {
        lock (_lock)
            _devices?.Dispose();
    }
}
