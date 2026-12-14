using System.Diagnostics;
using System.Runtime.CompilerServices;
using Client.Application.Ports;
using Client.Core.Media;
using Client.GStreamer.Interop;
using Gst;
using Microsoft.Extensions.Logging;

namespace Client.GStreamer.Video;

/// <summary>
/// The capture of one shown screen in a pipeline of its own: the source of the input, then the
/// <see cref="ScreenEncodingBranch"/>. The encoded frames and the preview are read out of their sinks
/// on threads of their own.
/// </summary>
internal sealed partial class GstScreenCapture : IScreenCapture
{
    private readonly string _name;
    private bool _isCamera;
    private readonly TaskCompletionSource<bool> _firstPicture = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly VideoCodec _codec;
    private readonly ILogger _logger;
    private readonly Pipeline _pipeline;
    private readonly ScreenEncodingBranch.Result _branch;
    private readonly IDisposable? _resource;
    private readonly Lock _lock = new();

    // Keyframes are made only when asked for: the SFU asks for one when a viewer joins and repeats a
    // request until the keyframe reaches it. A keyframe every 2 s on top of that was a burst every 2 s,
    // which lost packets on a slow uplink, and each loss brought a PLI and one more keyframe
    private readonly Action<EncodedVideoFrame> _onEncodedFrame;

    // The SFU repeats a request until the keyframe reaches it, and every viewer whose picture broke
    // asks as well. Each one answered at once made dozens of keyframes a second (49 PLI in two
    // seconds), and the bursts of those big frames lost the packets that asked for more. So a request
    // while one is on its way is left out, and one that comes this soon after a keyframe waits until
    // this long has passed: that keyframe may be the one that was lost, or came before a new viewer.
    // Under the lock.
    private static readonly TimeSpan MinKeyFrameSpacing = TimeSpan.FromMilliseconds(500);
    private long _lastEncodedKeyFrame;
    private long _keyFrameAsked;
    private volatile bool _isKeyFrameDeferred;

    // Why the keyframes came, for the log: a keyframe nobody asked for is one the encoder made by
    // itself (its own GOP, a new bitrate, a new picture size), a burst no viewer needed. Under the lock.
    private long _lastBitrateChange;
    private int _keyFrameRequests;
    private int _mergedKeyFrameRequests;
    private int _unaskedKeyFrames;

    // What the encoder puts out, logged every few seconds next to what the capture delivers
    private static readonly TimeSpan RateInterval = TimeSpan.FromSeconds(5);
    private long _rateStart;
    private int _encodedFrames;
    private int _encodedKeyFrames;

    // The statistics of the media, taken by the transport every window
    private readonly GstCodecTimer? _encoderTimer;
    private readonly GstBufferCounter? _captureCounter;
    private readonly GstVaStageTimer? _stageTimer;
    private readonly long _perfStarted = Stopwatch.GetTimestamp();
    private long _perfTaken;
    private long _perfBytes;
    private long _perfFrames;
    private long _perfKeyFrames;
    private long _perfKeyFrameBytes;
    private long _perfMaxKeyFrameBytes;
    private int _targetKbps;
    private StrongBox<double>? _sourceRate;

    // Lower the rate of a VA-API encoder that cannot go down to its bitrate, see EncoderFramerateGovernor
    private readonly GstFrameLimiter? _frameLimiter;
    private readonly EncoderFramerateGovernor? _framerateGovernor;

    // Keeps the preview to PreviewMaxFramerate; null where the capture is no faster
    private readonly GstFrameLimiter? _previewLimiter;

    private GstBusWatcher? _bus;
    private AppSinkReader? _encodedReader;
    private VideoFramePump? _previewPump;
    private bool _isDisposed;

    public string Description { get; }

    public Shared.Models.Media.H264Profile Profile => _branch.IsH264High
        ? Shared.Models.Media.H264Profile.High
        : Shared.Models.Media.H264Profile.ConstrainedBaseline;

    public event Action<Exception>? Failed;
    public event Action<RawVideoFrame>? PreviewFrameReady;
    public event Action<EncodedVideoFrame>? EncodedFrameReady;

    private GstScreenCapture(string name, VideoCodec codec, Pipeline pipeline, ScreenEncodingBranch.Result branch,
        IDisposable? resource, ILogger logger, int framerate)
    {
        _name = name;
        _codec = codec;
        _pipeline = pipeline;
        _branch = branch;
        _resource = resource;
        _logger = logger;

        Description = $"{branch.Encoder.ToLaunchString()}{(branch.IsH264High ? " (H.264 High)" : "")}, scaled on {branch.Scaler}";
        _onEncodedFrame = branch.IsH264High ? OnHighFrame : OnEncodedFrame;
        _perfTaken = _perfStarted;

        using (var encoder = branch.Bin.GetByName(ScreenEncodingBranch.EncoderName))
            _encoderTimer = encoder == null ? null : GstCodecTimer.Attach(encoder);

        using (var split = branch.Bin.GetByName(ScreenEncodingBranch.SplitName))
            _captureCounter = split == null ? null : GstBufferCounter.Attach(split, "sink");

        if (GstVaStageTimer.IsEnabled)
        {
            using var scaler = branch.Bin.GetByName(ScreenEncodingBranch.VaScalerName);
            _stageTimer = scaler == null ? null : GstVaStageTimer.Attach(scaler);
            LogStageTimer(logger, name, _stageTimer != null);
        }

        // Right after the valve, so a picture left out is neither queued nor converted
        if (framerate > ScreenEncodingBranch.PreviewMaxFramerate)
        {
            using var valve = branch.Bin.GetByName(ScreenEncodingBranch.PreviewValveName);
            _previewLimiter = valve == null ? null : GstFrameLimiter.Attach(valve, "src");
            _previewLimiter?.SetFramerate(ScreenEncodingBranch.PreviewMaxFramerate);
        }

        if (branch.Encoder.Factory.StartsWith("va", StringComparison.Ordinal) && framerate > 0)
        {
            using var queue = branch.Bin.GetByName(ScreenEncodingBranch.EncoderQueueName);
            _frameLimiter = queue == null ? null : GstFrameLimiter.Attach(queue, "src");
            _framerateGovernor = _frameLimiter == null ? null : new EncoderFramerateGovernor(framerate);
        }
    }

    /// <returns>Null when the input cannot be captured or an element is missing.</returns>
    public static GstScreenCapture? Create(VideoInput input, ScreenShareSettings settings, VideoCodec codec,
        string name, ILogger logger)
    {
        // A PipeWire capture keeps its frames on the GPU when the encoder can take them from there
        var isDmaBuf = input is PipeWireVideoInput && ScreenEncodingBranch.CanTakeDmaBuf(codec) &&
            VideoSourceFactory.RgbDmaBufCaps() != null;
        // What the compositor hands out before any pacing, where the capture reports it (PipeWire)
        var sourceRate = new StrongBox<double>(double.NaN);
        var source = VideoSourceFactory.Create(input, settings.Framerate,
            exception => LogCaptureFailed(logger, exception, name),
            (rate, caps) => LogCaptureRate(logger, name, rate, settings.Framerate, caps), isDmaBuf,
            rate =>
            {
                Volatile.Write(ref sourceRate.Value, rate);
                LogCompositorRate(logger, name, rate);
            }, maxHeight: settings.ScaleHeight);

        if (source == null)
        {
            LogSourceCreateFailed(logger, name, input);
            return null;
        }

        // The screen capture of Windows hands out Direct3D 11 textures
        var branch = ScreenEncodingBranch.Build(codec, settings,
            isD3D11Source: OperatingSystem.IsWindows() && input is MonitorVideoInput or WindowVideoInput,
            isDmaBufSource: isDmaBuf,
            onError: exception => LogBranchParseFailed(logger, exception, name),
            videoSettings: input is CameraVideoInput ? Client.Core.Settings.VideoSettings.Current.ForCamera() : null);

        if (branch == null)
        {
            source.Resource?.Dispose();
            source.Element.Dispose();
            LogBranchBuildFailed(logger, name);
            return null;
        }

        var pipeline = Pipeline.New($"capture_{name}");
        pipeline.Add(source.Element);
        pipeline.Add(branch.Bin);

        using var vaEncoder = isDmaBuf ? branch.Bin.GetByName(ScreenEncodingBranch.EncoderName) : null;
        var sharedVaContext = !isDmaBuf || (vaEncoder != null && GstVaContext.Prepare(pipeline, vaEncoder));
        if (!sharedVaContext)
            LogVaContextFailed(logger, name);
        else if (isDmaBuf)
            LogVaContextReady(logger, name);

        if (!sharedVaContext || !source.Element.Link(branch.Bin))
        {
            LogBranchBuildFailed(logger, name);
            source.Resource?.Dispose();
            branch.Preview.Dispose();
            branch.Encoded.Dispose();
            pipeline.SetState(State.Null);
            pipeline.Dispose();
            return null;
        }

        // The pipeline holds them from here on
        source.Element.Dispose();

        return new GstScreenCapture(name, codec, pipeline, branch, source.Resource, logger, settings.Framerate)
        {
            _isCamera = input is CameraVideoInput,
            _targetKbps = settings.EffectiveBitrateKbps,
            _sourceRate = sourceRate
        };
    }

    public bool Start()
    {
        lock (_lock)
        {
            if (_isDisposed || _bus != null)
                return false;

            _bus = new GstBusWatcher(_pipeline.GetBus(), MessageType.Error | MessageType.Warning, OnMessage,
                $"capture_{_name}", _logger);

            var loggedEncodedCaps = false;
            _encodedReader = new AppSinkReader(_branch.Encoded, $"encoded_{_name}",
                sample =>
                {
                    if (!loggedEncodedCaps)
                    {
                        using var caps = sample.GetCaps();
                        LogEncodedCaps(_logger, _name, caps?.ToString() ?? "");
                        loggedEncodedCaps = true;
                    }
                    using var buffer = sample.GetBuffer();

                    if (buffer != null && EncodedFrameReady != null)
                        GstEncodedNative.Read(buffer, _onEncodedFrame);
                },
                exception => LogEncodedFrameFailed(_logger, exception, _name));

            _previewPump = new VideoFramePump(_branch.Preview, _branch.PreviewKind, $"preview_{_name}",
                frame => PreviewFrameReady?.Invoke(frame with { Timestamp = -1 }),
                exception => LogPreviewFrameFailed(_logger, exception, _name),
                kind =>
                {
                    var reason = $"Cannot deliver {kind} capture preview.";
                    LogPreviewFrameFailed(_logger, new InvalidOperationException(reason), _name);
                    VideoSurfaceSupport.ReportFailure(VideoSurfaceKinds.DmaBuf, reason);
                });

            if (_pipeline.SetState(State.Playing) == StateChangeReturn.Failure)
            {
                LogStartFailed(_logger, _name);
                return false;
            }
        }

        if (_isCamera && (!_firstPicture.Task.Wait(TimeSpan.FromSeconds(5)) || !_firstPicture.Task.Result))
        {
            LogStartFailed(_logger, _name);
            return false;
        }
        LogStarted(_logger, _name, Description);
        return true;
    }

    // On the thread of the reader. The SPS before a keyframe of High asks the decoder to hold back no
    // more frames than there are references, see H264SpsBuffering
    private unsafe void OnHighFrame(EncodedVideoFrame frame)
    {
        if (!frame.IsKeyFrame ||
            H264SpsBuffering.Rewrite(new ReadOnlySpan<byte>((void*)frame.Data, frame.Length)) is not { } accessUnit)
        {
            OnEncodedFrame(frame);
            return;
        }

        fixed (byte* data = accessUnit)
            OnEncodedFrame(new EncodedVideoFrame((IntPtr)data, accessUnit.Length, frame.Timestamp, true));
    }

    // On the thread of the reader
    private void OnEncodedFrame(EncodedVideoFrame frame)
    {
        _firstPicture.TrySetResult(true);
        if (frame.IsKeyFrame)
        {
            _encodedKeyFrames++;

            lock (_lock)
            {
                // The first one starts the stream
                if (_keyFrameAsked == 0 && _lastEncodedKeyFrame != 0)
                {
                    _unaskedKeyFrames++;
                    LogUnaskedKeyFrame(_logger, _name, frame.Length,
                        _lastBitrateChange == 0 ? null : (long)Stopwatch.GetElapsedTime(_lastBitrateChange).TotalMilliseconds);
                }

                _lastEncodedKeyFrame = Stopwatch.GetTimestamp();
                _keyFrameAsked = 0;
            }
        }
        else if (_isKeyFrameDeferred)
        {
            lock (_lock)
            {
                if (!_isDisposed && _isKeyFrameDeferred &&
                    Stopwatch.GetElapsedTime(_lastEncodedKeyFrame) >= MinKeyFrameSpacing)
                    AskForKeyFrame();
            }
        }

        // The first frame starts the count, so the setup of the pipeline is not counted as time
        // the encoder put out nothing
        if (_rateStart == 0)
            _rateStart = Stopwatch.GetTimestamp();

        _encodedFrames++;
        CountForPerf(frame);
        GovernFramerate(frame);

        if (Stopwatch.GetElapsedTime(_rateStart) >= RateInterval)
        {
            int requests, merged, unasked;

            lock (_lock)
            {
                (requests, merged, unasked) = (_keyFrameRequests, _mergedKeyFrameRequests, _unaskedKeyFrames);
                (_keyFrameRequests, _mergedKeyFrameRequests, _unaskedKeyFrames) = (0, 0, 0);
            }

            LogEncodedRate(_logger, _name, _encodedFrames / Stopwatch.GetElapsedTime(_rateStart).TotalSeconds,
                _encodedKeyFrames, unasked, requests, merged);
            _rateStart = Stopwatch.GetTimestamp();
            _encodedFrames = 0;
            _encodedKeyFrames = 0;
        }

        EncodedFrameReady?.Invoke(frame);
    }

    // On the thread of the reader
    private void GovernFramerate(EncodedVideoFrame frame)
    {
        if (_framerateGovernor is not { } governor ||
            !governor.OnFrame(Stopwatch.GetElapsedTime(_perfStarted), frame.Length, frame.IsKeyFrame, Volatile.Read(ref _targetKbps)))
            return;

        _frameLimiter!.SetFramerate(governor.IsLimited ? governor.Limit : null);
        LogFramerateLimit(_logger, _name, governor.Limit, governor.IsLimited, Volatile.Read(ref _targetKbps));
    }

    // On the thread of the reader
    private void CountForPerf(EncodedVideoFrame frame)
    {
        Interlocked.Add(ref _perfBytes, frame.Length);

        if (!frame.IsKeyFrame)
        {
            Interlocked.Increment(ref _perfFrames);
            return;
        }

        Interlocked.Increment(ref _perfKeyFrames);
        Interlocked.Add(ref _perfKeyFrameBytes, frame.Length);

        long largest;

        do
        {
            largest = Interlocked.Read(ref _perfMaxKeyFrameBytes);
        } while (frame.Length > largest &&
                 Interlocked.CompareExchange(ref _perfMaxKeyFrameBytes, frame.Length, largest) != largest);
    }

    public EncoderPerf? TakePerf()
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(Interlocked.Exchange(ref _perfTaken, now), now).TotalSeconds;

        if (seconds <= 0)
            return null;

        var bytes = Interlocked.Exchange(ref _perfBytes, 0);
        var frames = Interlocked.Exchange(ref _perfFrames, 0);
        var keyFrames = Interlocked.Exchange(ref _perfKeyFrames, 0);
        var keyFrameBytes = Interlocked.Exchange(ref _perfKeyFrameBytes, 0);
        var maxKeyFrame = Interlocked.Exchange(ref _perfMaxKeyFrameBytes, 0);
        var captured = _captureCounter?.Take() ?? 0;
        var (input, output, durations) = _encoderTimer?.Take() ?? (0, frames + keyFrames, default);

        return new EncoderPerf(_branch.Encoder.Factory, _branch.Scaler, captured / seconds, input / seconds,
            output / seconds, durations, bytes * 8 / 1000.0 / seconds, Volatile.Read(ref _targetKbps), (int)keyFrames,
            (int)maxKeyFrame, frames > 0 ? (int)Math.Max(0, (bytes - keyFrameBytes) / frames) : 0)
        {
            SourcePerSecond = _sourceRate is { } rate && Volatile.Read(ref rate.Value) is var value && !double.IsNaN(value)
                ? value
                : null,
            LimitedPerSecond = (_frameLimiter?.TakeDropped() ?? 0) / seconds,
            Stages = _stageTimer?.Take()
        };
    }

    // Under the lock: the reader disposes the wrapper of the sink when it stops
    public void RequestKeyFrame(bool isUrgent = false)
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            _keyFrameRequests++;

            if (!isUrgent)
            {
                // The one asked for answers this request too
                if (_keyFrameAsked != 0 && Stopwatch.GetElapsedTime(_keyFrameAsked) < MinKeyFrameSpacing)
                {
                    _mergedKeyFrameRequests++;
                    return;
                }

                // Made by the next frame after the spacing, see OnEncodedFrame
                if (_lastEncodedKeyFrame != 0 && Stopwatch.GetElapsedTime(_lastEncodedKeyFrame) < MinKeyFrameSpacing)
                {
                    if (_isKeyFrameDeferred)
                        _mergedKeyFrameRequests++;

                    _isKeyFrameDeferred = true;
                    return;
                }
            }

            AskForKeyFrame();
        }
    }

    // Under the lock
    private void AskForKeyFrame()
    {
        _isKeyFrameDeferred = false;
        _keyFrameAsked = Stopwatch.GetTimestamp();
        GstEncodedNative.RequestKeyFrame(_branch.Encoded);
    }

    public void SetBitrate(int kbps)
    {
        lock (_lock)
        {
            if (!_isDisposed)
                ScreenEncodingBranch.SetBitrate(_branch.Bin, _codec, _branch.Encoder, kbps);

            _lastBitrateChange = Stopwatch.GetTimestamp();
            Volatile.Write(ref _targetKbps, kbps);
        }
    }

    public void SetPreviewShown(bool isShown)
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            using var valve = _branch.Bin.GetByName(ScreenEncodingBranch.PreviewValveName);
            valve?.SetProperty("drop", !isShown);
        }
    }

    public void SetPreviewHeight(int height)
    {
        lock (_lock)
        {
            if (!_isDisposed)
                ScreenEncodingBranch.SetPreviewHeight(_branch.Bin, height);
        }
    }

    private void OnMessage(Message message)
    {
        if (message.Type == MessageType.Error)
            _firstPicture.TrySetResult(false);
        var (error, debug) = message.Type == MessageType.Error ? message.ParseError() : message.ParseWarning();
        if (_isCamera && message.Type == MessageType.Error &&
            _firstPicture.Task.IsCompletedSuccessfully && _firstPicture.Task.Result)
            Failed?.Invoke(new InvalidOperationException(error.Message));
        LogPipelineMessage(_logger, _name, message.Type, GstNative.GetPath(GstNative.GetMessageSource(message)),
            error.Message, debug);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
        }

        _encoderTimer?.Dispose();

        // The readers and the feeding threads work on elements of the pipeline, so they stop first
        _encodedReader?.Dispose();
        _previewPump?.Dispose();
        _resource?.Dispose();

        _pipeline.SetState(State.Null);
        _bus?.Dispose();

        if (_encodedReader == null)
            _branch.Encoded.Dispose();

        if (_previewPump == null)
            _branch.Preview.Dispose();

        _branch.Bin.Dispose();
        _pipeline.Dispose();
    }
}
