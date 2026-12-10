using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Client.GStreamer.Interop;
using Gst;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Audio;

/// <summary>
/// One hardware clock, playback mix and processed microphone for all native peers. The echo probe
/// and microphone DSP live in the same top-level pipeline, as webrtcdsp requires.
/// </summary>
public sealed class GstVoiceAudioDevice(GstAudioDeviceProvider devices, ILogger<GstVoiceAudioDevice> logger)
    : IVoiceAudioDevice, IDisposable
{
    private readonly Lock _lock = new();
    private Pipeline? _pipeline;
    private IDisposable? _outputBinding;
    private Element? _playout;
    private GstBusWatcher? _bus;
    private string? _echoProbe;
    private GstProcessedMicrophone? _capture;
    private Options? _captureSettings;
    private int _captureGeneration;
    private Microphone[] _owners = [];
    private ulong _nextTimestamp;
    private static int _probeCount;

    // Integration checks use a clocked fakesink without opening the user's speakers.
    internal string? PlaybackSink { get; init; }
    internal bool IsRunning { get { lock (_lock) return _pipeline != null; } }
    internal int CaptureGeneration { get { lock (_lock) return _captureGeneration; } }

    public event Action<string>? Failed;

    public bool StartPlayback(AudioPlayoutHandler read)
    {
        lock (_lock)
        {
            if (_pipeline != null)
                return true;
            try
            {
                _echoProbe = ElementFactory.Find(MicrophoneProcessing.EchoProbeElementName) != null
                    ? $"native_echo_{Interlocked.Increment(ref _probeCount)}" : null;
                var probe = _echoProbe == null ? "" :
                    $"audioconvert ! {MicrophoneProcessing.EchoProbeCaps} ! " +
                    $"{MicrophoneProcessing.EchoProbeElementName} name={_echoProbe} ! ";
                _pipeline = (Pipeline)Global.ParseLaunch(
                    "appsrc name=playout is-live=true format=time block=false max-buffers=2 max-bytes=0 " +
                    "max-time=20000000 leaky-type=downstream " +
                    "caps=\"audio/x-raw,format=S16LE,rate=48000,channels=2,layout=interleaved\" ! " +
                    "clocksync name=playout_clock sync=true sync-to-first=false ! " +
                    // Buffer only after pacing. This supplies the output's processing deadline
                    // and tolerates scheduler jitter without reading NetEq ahead of the clock.
                    "queue name=playout_cushion max-size-buffers=0 max-size-bytes=0 " +
                    "max-size-time=60000000 min-threshold-time=20000000 ! " +
                    "audioconvert ! " + VoicePlaybackSink.ShapingDescription + probe +
                    "audioconvert ! audioresample ! " + (PlaybackSink ?? VoicePlaybackSink.Description));
                _playout = _pipeline.GetByName("playout") ?? throw new InvalidOperationException("Missing playout source");
                var pipeline = _pipeline;
                var playout = _playout;
                var pcm = new short[960];
                ulong? timingStarted = null;
                long maximumLead = 0;
                var framesPushed = 0;
                _nextTimestamp = 0;
                // need-data means queue space, not a hardware tick. clocksync blocks this
                // streaming thread until the buffer's PTS before allowing the next pull.
                // No queue may be inserted between appsrc and clocksync: it would allow
                // NetEq to be read ahead into that queue instead of pacing each 10 ms frame.
                playout.ConnectSignal("need-data", (_, _) =>
                {
                    try
                    {
                        var now = GstPcmNative.RunningTime(pipeline);
                        if (now > _nextTimestamp + 50_000_000)
                        {
                            // Keep one NetEq pull per output frame. Bulk pulls here turn
                            // a scheduling stall into additional skips in every received voice.
                            logger.LogWarning("Audio output resumed {DelayMs:F0} ms late; resynchronizing output timestamps",
                                (now - _nextTimestamp) / 1e6);
                            _nextTimestamp = now;
                        }
                        read(pcm);
                        GstPcmNative.Push(playout, pcm, _nextTimestamp);
                        var lead = (long)_nextTimestamp - (long)now;
                        maximumLead = Math.Max(maximumLead, lead);
                        framesPushed++;
                        timingStarted ??= now;
                        if (now - timingStarted.Value >= 5_000_000_000)
                        {
                            logger.LogDebug("Playout pacing: {FramesPerSecond:F1} frames/s, clock lead {LeadMs:F1} ms, maximum {MaxLeadMs:F1} ms",
                                framesPushed * 1e9 / (now - timingStarted.Value), lead / 1e6, maximumLead / 1e6);
                            timingStarted = now;
                            framesPushed = 0;
                            maximumLead = 0;
                        }
                        _nextTimestamp += 10_000_000;
                    }
                    catch (Exception error)
                    {
                        logger.LogError(error, "Failed to pull native playout PCM");
                        Array.Clear(pcm);
                        GstPcmNative.Push(playout, pcm, _nextTimestamp);
                        _nextTimestamp += 10_000_000;
                    }
                    return null;
                });
                _outputBinding = VoicePlaybackSink.BindDevice(_pipeline);
                devices.InputDevicesChanged += OnInputDevicesChanged;
                _bus = new GstBusWatcher(_pipeline.GetBus(),
                    MessageType.Element | MessageType.Error | MessageType.Warning | MessageType.Latency,
                    OnMessage, "native audio", logger);
                if (_pipeline.SetState(State.Playing) == StateChangeReturn.Failure)
                    throw new InvalidOperationException("Cannot start native audio playback");
                return true;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Cannot start GStreamer audio for libwebrtc");
                StopPlayback();
                return false;
            }
        }
    }

    private void OnMessage(Message message)
    {
        if (message.Type == MessageType.Latency)
        {
            // There is no GLib main loop to handle latency changes when a microphone is added
            // or its gate changes. Keep the output and the echo probe on the same latency.
            var pipeline = Volatile.Read(ref _pipeline);
            if (pipeline != null)
            {
                pipeline.RecalculateLatency();
                // Not looked up by name: the device binding owns the wrapper of the sink
                logger.LogDebug("Audio output latency {LatencyMs} ms (sink: {Sink})",
                    pipeline.GetConfiguredLatency().TotalMilliseconds, VoicePlaybackSink.Description);
            }
        }
        else if (message.Type == MessageType.Element)
            Volatile.Read(ref _capture)?.OnMessage(message);
        else
        {
            var (error, debug) = message.Type == MessageType.Error ? message.ParseError() : message.ParseWarning();
            logger.LogWarning("Native audio {Type}: {Message} ({Debug})", message.Type, error.Message, debug);
            var failedPipeline = Volatile.Read(ref _pipeline);
            if (message.Type == MessageType.Error && IsFromCapture(message))
                // A microphone that went away ends its branch, not the call: the peers send silence
                // until the device is back
                ThreadPool.QueueUserWorkItem(_ => DropCapture(failedPipeline));
            else if (message.Type == MessageType.Error)
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    // Subscribers may close a peer and stop the pipeline. Never do that on the
                    // bus thread, whose shutdown waits for the current handler to return.
                    try
                    {
                        if (failedPipeline != null && ReferenceEquals(Volatile.Read(ref _pipeline), failedPipeline))
                            Failed?.Invoke(error.Message);
                    }
                    catch (Exception failure) { logger.LogWarning(failure, "Native audio failure handler failed"); }
                });
        }
    }

    private static bool IsFromCapture(Message message) =>
        GstNative.GetPath(GstNative.GetMessageSource(message)).Contains($"/{GstProcessedMicrophone.BranchName}/",
            StringComparison.Ordinal);

    private void DropCapture(Pipeline? failedPipeline)
    {
        lock (_lock)
        {
            if (failedPipeline == null || !ReferenceEquals(_pipeline, failedPipeline))
                return;
            if (Interlocked.Exchange(ref _capture, null) is not { } capture)
                return;
            logger.LogWarning("Microphone capture stopped; waiting for the device to come back");
            capture.Dispose();
            _captureSettings = null;
        }
    }

    // Stops the capture of an unplugged microphone and starts it again when the device is back
    private void OnInputDevicesChanged()
    {
        try
        {
            lock (_lock)
            {
                if (_pipeline == null || _owners.Length == 0 ||
                    _owners[^1].Settings is not { Input: DeviceAudioInput { DeviceId: { } deviceId } } options)
                    return;
                var isConnected = devices.GetInputDevices().Any(device => device.Id == deviceId);
                if (!isConnected && _capture != null)
                {
                    logger.LogInformation("Microphone {Device} disconnected", deviceId);
                    Interlocked.Exchange(ref _capture, null)?.Dispose();
                    _captureSettings = null;
                }
                else if (isConnected && _capture == null)
                {
                    logger.LogInformation("Microphone {Device} connected, restarting the capture", deviceId);
                    Rebuild(options);
                }
            }
        }
        catch (Exception error)
        {
            // Raised on the thread pool, where an exception would end the process
            logger.LogWarning(error, "Failed to follow the microphone after a device change");
        }
    }

    public IProcessedMicrophone? CreateMicrophone(AudioInput input, double volume, NoiseSuppressionLevel suppression,
        VoiceGateOptions? gate, bool echoCancellation, bool autoGainControl) =>
        input is DeviceAudioInput or ToneAudioInput or FileAudioInput
            ? new Microphone(this, new Options(input, volume, suppression, gate, echoCancellation, autoGainControl))
            : null;

    private sealed record Options(AudioInput Input, double Volume, NoiseSuppressionLevel Suppression,
        VoiceGateOptions? Gate, bool EchoCancellation, bool AutoGainControl);

    private bool Activate(Microphone owner)
    {
        lock (_lock)
        {
            if (_pipeline == null)
                return false;
            var previous = _owners;
            _owners = [.. previous.Where(item => item != owner), owner];
            if (ConfigureCapture(owner.Settings))
                return true;
            _owners = previous;
            if (previous.Length > 0)
                ConfigureCapture(previous[^1].Settings);
            return false;
        }
    }

    private bool ConfigureCapture(Options options)
    {
        // Volume and gate options belong to the tail of the chain and can change in place.
        // Rebuilding for an owner handoff would discard the learned RNNoise state in both
        // noise suppression and voice detection even though their processing is unchanged.
        if (_capture != null && _captureSettings is { } current &&
            current.Input == options.Input && current.Suppression == options.Suppression &&
            current.EchoCancellation == options.EchoCancellation && current.AutoGainControl == options.AutoGainControl)
        {
            _capture.SetVolume(options.Volume);
            _capture.SetVoiceGate(options.Gate);
            _captureSettings = options;
            return true;
        }

        return Rebuild(options);
    }

    private bool Rebuild(Options options)
    {
        var previous = Interlocked.Exchange(ref _capture, null);
        _captureSettings = null;
        previous?.Dispose();
        try
        {
            var source = options.Input is DeviceAudioInput device
                ? devices.CreateInputElement(device.DeviceId) : FileAudioSource.CreateElement(options.Input);
            if (source == null || _pipeline == null)
            {
                source?.Dispose();
                return false;
            }
            var capture = new GstProcessedMicrophone(_pipeline, source, options.Volume, options.Suppression,
                options.Gate, options.EchoCancellation ? _echoProbe : null, options.AutoGainControl,
                // A macOS device stamps its buffers from its own sample counter: see CaptureTimestamps
                OperatingSystem.IsMacOS() && options.Input is DeviceAudioInput, logger);
            capture.SamplesReady += ForwardSamples;
            Volatile.Write(ref _capture, capture);
            if (capture.Start())
            {
                _captureSettings = options;
                _captureGeneration++;
                return true;
            }
            Interlocked.Exchange(ref _capture, null)?.Dispose();
        }
        catch (Exception error)
        {
            logger.LogError(error, "Cannot start processed microphone for libwebrtc");
        }
        return false;
    }

    private void ForwardSamples(ReadOnlySpan<short> samples)
    {
        var owners = Volatile.Read(ref _owners);
        if (owners.Length == 0)
            return;

        // All owners receive the same processed PCM. Scan it once, regardless of peer count.
        var peak = 0;
        foreach (var sample in samples)
            peak = Math.Max(peak, Math.Abs((int)sample));
        foreach (var owner in owners)
            owner.Deliver(samples, peak);
    }

    private void Release(Microphone owner)
    {
        lock (_lock)
        {
            var wasCurrent = _owners.LastOrDefault() == owner;
            _owners = _owners.Where(item => item != owner).ToArray();
            if (_owners.Length == 0)
            {
                Interlocked.Exchange(ref _capture, null)?.Dispose();
                _captureSettings = null;
            }
            else if (wasCurrent)
                ConfigureCapture(_owners[^1].Settings);
        }
    }

    public void StopPlayback()
    {
        lock (_lock)
        {
            devices.InputDevicesChanged -= OnInputDevicesChanged;
            _owners = [];
            Interlocked.Exchange(ref _capture, null)?.Dispose();
            _captureSettings = null;
            // Bus handlers never take this lock, and stop before their element wrappers are freed.
            _bus?.Dispose();
            _bus = null;
            _outputBinding?.Dispose();
            _outputBinding = null;
            _pipeline?.SetState(State.Null);
            _playout?.Dispose();
            _playout = null;
            _pipeline?.Dispose();
            _pipeline = null;
            _echoProbe = null;
        }
    }

    public void Dispose() => StopPlayback();

    private sealed class Microphone(GstVoiceAudioDevice device, Options options) : IProcessedMicrophone
    {
        public Options Settings { get; private set; } = options;
        private int _peak;
        private volatile bool _disposed;
        public event AudioSamplesHandler? SamplesReady;
        public bool Start() => !_disposed && device.Activate(this);
        public void Deliver(ReadOnlySpan<short> samples, int peak)
        {
            if (_disposed)
                return;
            int previous;
            do { previous = Volatile.Read(ref _peak); }
            while (peak > previous && Interlocked.CompareExchange(ref _peak, peak, previous) != previous);
            SamplesReady?.Invoke(samples);
        }
        public double TakeLevel() => Math.Min(1, Interlocked.Exchange(ref _peak, 0) / 32768.0);
        public VoiceGateSummary? TakeGateSummary() => Volatile.Read(ref device._capture)?.TakeGateSummary();
        public void SetVolume(double volume)
        {
            lock (device._lock)
            {
                Settings = Settings with { Volume = volume };
                if (device._owners.LastOrDefault() == this)
                    device._capture?.SetVolume(volume);
            }
        }
        public void SetVoiceGate(VoiceGateOptions? gate)
        {
            lock (device._lock)
            {
                Settings = Settings with { Gate = gate };
                if (device._owners.LastOrDefault() == this)
                    device._capture?.SetVoiceGate(gate);
            }
        }
        public void Dispose()
        {
            _disposed = true;
            device.Release(this);
        }
    }
}
