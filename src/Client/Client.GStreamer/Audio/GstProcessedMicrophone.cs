using System.Runtime.InteropServices;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Settings;
using Client.GStreamer.Interop;
using Gst;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Audio;

/// <summary>The same microphone processing as the test, ending in 10 ms PCM instead of an encoder.</summary>
internal sealed class GstProcessedMicrophone : IDisposable
{
    private readonly Pipeline _pipeline;
    private readonly Bin _branch;
    private readonly List<Gst.GObject.Object> _wrappers = [];
    private readonly Lock _lock = new();
    private readonly VoiceGate? _gate;
    private readonly nint _levelHandle;
    private readonly nint _voiceHandle;
    private readonly Element? _volume;
    private readonly AppSinkReader _reader;
    private readonly Pad _pcmInput;
    private readonly ILogger _logger;
    // Never read: the reference keeps the probe callback alive for as long as the microphone is
    private readonly CaptureTimestamps? _captureTimestamps;
    private long _lastLatencyReport;
    private long _maxAge;
    private int _lateFrames;
    private bool _disposed;

    // Diagnostics of the crackle: holes in the PCM timeline, counted where the appsink takes the
    // buffers (streaming thread) and where its reader hands them on. A hole only on the reader's side
    // is a buffer the appsink dropped; one already at its input, or a DISCONT flag, comes from upstream.
    private readonly PadProbeCallback _inputProbe;
    private long _inputEnd = -1;
    private int _inputHoles;
    private long _inputHoleNs;
    private int _inputDisconts;
    private long _readerEnd = -1;
    private int _readerHoles;
    private long _readerHoleNs;
    private long _lastStreamReport;

    /// <summary>The name of the bin of the microphone in the pipeline.</summary>
    public const string BranchName = "native_microphone";

    public event AudioSamplesHandler? SamplesReady;

    public GstProcessedMicrophone(Pipeline pipeline, Element source, double volume,
        NoiseSuppressionLevel suppression, VoiceGateOptions? gate, string? echoProbe, bool autoGainControl,
        bool restampCapture, ILogger logger)
    {
        _pipeline = pipeline;
        _logger = logger;
        _branch = Bin.New(BranchName);
        try
        {
            // Before BuildMonitor takes the source: the pad of a capture device is restamped from the start
            if (restampCapture && source.GetStaticPad("src") is { } sourceOutput)
            {
                _wrappers.Add(sourceOutput);
                _captureTimestamps = new CaptureTimestamps(pipeline, sourceOutput);
            }
            // BuildMonitor takes ownership of the source, including on failure.
            var monitor = MicrophoneChain.BuildMonitor(source, volume, suppression, echoProbe, autoGainControl,
                "fakesink sync=false async=false") ?? throw new InvalidOperationException("Cannot build microphone processing");
            _wrappers.Add(monitor);
            var output = Global.ParseBinFromDescription(
                "audioconvert ! audioresample ! audio/x-raw,format=S16LE,rate=48000,channels=1,layout=interleaved ! " +
                "audiobuffersplit output-buffer-duration=1/100 ! " +
                "appsink name=pcm sync=false async=false max-buffers=2 drop=true", true)
                ?? throw new InvalidOperationException("Cannot build microphone PCM output");
            _wrappers.Add(output);
            _branch.Add(monitor);
            _branch.Add(output);
            if (!monitor.Link(output))
                throw new InvalidOperationException("Cannot link microphone PCM output");

            _volume = Track(monitor.GetByName(MicrophoneChain.InputVolumeName));
            var level = Track(monitor.GetByName(MicrophoneChain.GateLevelName));
            var valve = Track(monitor.GetByName(MicrophoneChain.GateValveName));
            var delay = Track(monitor.GetByName(MicrophoneChain.GateDelayName));
            var voice = Track(monitor.GetByName(MicrophoneChain.VoiceLevelName));
            var voiceValve = Track(monitor.GetByName(MicrophoneChain.VoiceValveName));
            if (level != null && valve != null && delay != null)
            {
                var detector = voice != null && voiceValve != null ? new VoiceGate.VoiceDetector(voice, voiceValve) : null;
                _gate = new VoiceGate("native_microphone", level, valve, delay, detector, gate);
                _levelHandle = level.Handle;
                _voiceHandle = voice?.Handle ?? 0;
            }

            pipeline.Add(_branch);
            var sink = output.GetByName("pcm") ?? throw new InvalidOperationException("Missing PCM sink");
            _pcmInput = sink.GetStaticPad("sink") ?? throw new InvalidOperationException("Missing PCM input pad");
            _wrappers.Add(_pcmInput);
            _inputProbe = OnPcmInput;
            _pcmInput.AddProbe(PadProbeType.Buffer, _inputProbe);
            _reader = new AppSinkReader(sink, "native microphone", OnSample,
                error => logger.LogWarning(error, "Failed to deliver processed microphone PCM"));
        }
        catch
        {
            _branch.SetState(State.Null);
            pipeline.Remove(_branch);
            foreach (var wrapper in _wrappers)
                wrapper.Dispose();
            _branch.Dispose();
            throw;
        }
    }

    private Element? Track(Element? element)
    {
        if (element != null)
            _wrappers.Add(element);
        return element;
    }

    public bool Start() => _branch.SyncStateWithParent();

    // A 10 ms buffer of 48 kHz mono S16 is 960 bytes; a hole is a start later than the previous end
    // by more than half a frame, so resampler rounding is not counted.
    private const long HoleToleranceNs = 5_000_000;

    private static long EndOf(long pts, long bytes) => pts + bytes / 2 * 1_000_000_000L / 48_000;

    private PadProbeReturn OnPcmInput(Pad pad, PadProbeInfo info)
    {
        using var buffer = info.GetBuffer();
        if (buffer == null)
            return PadProbeReturn.Ok;

        // The first buffer of a stream always carries it
        if (buffer.HasFlags(BufferFlags.Discont) && _inputEnd >= 0)
            Interlocked.Increment(ref _inputDisconts);

        var pts = GstVideoNative.GetPts(buffer.Handle);
        if (pts < 0)
            return PadProbeReturn.Ok;

        if (_inputEnd >= 0 && pts - _inputEnd > HoleToleranceNs)
        {
            Interlocked.Increment(ref _inputHoles);
            Interlocked.Add(ref _inputHoleNs, pts - _inputEnd);
        }
        _inputEnd = EndOf(pts, (long)buffer.GetSize());
        return PadProbeReturn.Ok;
    }

    private void TrackReaderTimeline(long pts, long bytes, long now)
    {
        if (_readerEnd >= 0 && pts - _readerEnd > HoleToleranceNs)
        {
            _readerHoles++;
            _readerHoleNs += pts - _readerEnd;
        }
        _readerEnd = EndOf(pts, bytes);

        if (now - _lastStreamReport < 5_000_000_000)
            return;
        _lastStreamReport = now;

        var inputHoles = Interlocked.Exchange(ref _inputHoles, 0);
        var inputHoleNs = Interlocked.Exchange(ref _inputHoleNs, 0);
        var disconts = Interlocked.Exchange(ref _inputDisconts, 0);
        var readerHoles = _readerHoles;
        var readerHoleNs = _readerHoleNs;
        _readerHoles = 0;
        _readerHoleNs = 0;

        // The holes the reader sees include those already at the input; the rest the appsink dropped
        if (inputHoles > 0 || disconts > 0 || readerHoles > 0)
            _logger.LogWarning(
                "Microphone stream holes in 5 s: upstream {InputHoles} ({InputHoleMs:F0} ms), DISCONT {Disconts}; " +
                "after the PCM appsink {ReaderHoles} ({ReaderHoleMs:F0} ms)",
                inputHoles, inputHoleNs / 1e6, disconts, readerHoles, readerHoleNs / 1e6);
    }

    private void OnSample(Sample sample)
    {
        using var buffer = sample.GetBuffer();
        if (buffer == null)
            return;

        // Measure capture age without cutting holes into the PCM stream. Queue limits handle
        // backlog; this boundary cannot communicate skipped time to the native custom source.
        var pts = GstVideoNative.GetPts(buffer.Handle);
        if (pts >= 0 && GstTimingNative.GetCurrentRunningTime(_pipeline.Handle) is { } clockNow)
            TrackReaderTimeline(pts, (long)buffer.GetSize(), clockNow);
        if (pts >= 0 && GstTimingNative.ToRunningTime(_pcmInput.Handle, pts) is { } captured &&
            GstTimingNative.GetCurrentRunningTime(_pipeline.Handle) is { } now)
        {
            var age = Math.Max(0, now - captured);
            _maxAge = Math.Max(_maxAge, age);
            var late = age > 150_000_000;
            if (late)
                _lateFrames++;
            if (now - _lastLatencyReport >= 5_000_000_000)
            {
                _logger.LogDebug("Microphone PCM age: {AgeMs:F1} ms, maximum {MaxAgeMs:F1} ms; {LateFrames} frames over 150 ms",
                    age / 1e6, _maxAge / 1e6, _lateFrames);
                _lastLatencyReport = now;
                _maxAge = 0;
                _lateFrames = 0;
            }
        }
        using var map = buffer.Map(MapFlags.Read);
        var samples = MemoryMarshal.Cast<byte, short>(map.Span);
        SamplesReady?.Invoke(samples);
    }

    public void OnMessage(Message message)
    {
        lock (_lock)
        {
            if (_disposed || _gate == null)
                return;
            var source = GstNative.GetMessageSource(message);
            if (source == _levelHandle || source == _voiceHandle)
                _gate.Update(source, message);
        }
    }

    public VoiceGateSummary? TakeGateSummary() { lock (_lock) return _disposed ? null : _gate?.TakeSummary(); }
    public void SetVolume(double volume) { lock (_lock) { if (!_disposed) _volume?.SetProperty("volume", volume); } }
    public void SetVoiceGate(VoiceGateOptions? options) { lock (_lock) { if (!_disposed) _gate?.SetOptions(options); } }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        _reader.Dispose();
        _branch.SetState(State.Null);
        _pipeline.Remove(_branch);
        foreach (var wrapper in _wrappers)
            wrapper.Dispose();
        _branch.Dispose();
    }
}
