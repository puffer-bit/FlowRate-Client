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

    // The portal closes the picked source itself, also to let another one be picked for the running share,
    // and tells of it: an error of such a source is no failure of the capture
    private bool _isPortalSource;
    private readonly TaskCompletionSource<bool> _firstPicture = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly VideoCodec _codec;
    private readonly ILogger _logger;
    private readonly Pipeline _pipeline;
    private readonly ScreenEncodingBranch.Result _branch;
    private readonly IDisposable? _resource;
    private readonly Lock _lock = new();

    private readonly Action<EncodedVideoFrame> _onEncodedFrame;

    // Under the lock
    private readonly KeyFrameRequests _keyFrames;
    private long _lastBitrateChange;

    // What the encoder puts out, logged every few seconds next to what the capture delivers
    private static readonly TimeSpan RateInterval = TimeSpan.FromSeconds(5);
    private long _rateStart;
    private int _encodedFrames;
    private int _encodedKeyFrames;

    // Taken by the transport every window
    private readonly ScreenCaptureStats _stats;
    private readonly long _started = Stopwatch.GetTimestamp();
    private int _targetKbps;

    // Lower the rate of a VA-API encoder that cannot go down to its bitrate, see EncoderFramerateGovernor
    private readonly GstFrameLimiter? _frameLimiter;
    private readonly EncoderFramerateGovernor? _framerateGovernor;

    private GstBusWatcher? _bus;
    private AppSinkReader? _encodedReader;
    private VideoFramePump? _previewPump;
    private int _isFailed;
    private bool _isDisposed;

    public string Description { get; }

    public Shared.Models.Media.H264Profile Profile => _branch.IsH264High
        ? Shared.Models.Media.H264Profile.High
        : Shared.Models.Media.H264Profile.ConstrainedBaseline;

    public event Action<Exception>? Failed;
    public event Action<RawVideoFrame>? PreviewFrameReady;
    public event Action<EncodedVideoFrame>? EncodedFrameReady;

    public string? StartFailure => _startFailure;

    // The first error of the pipeline before the capture started, as Start tells it
    private volatile string? _startFailure;

    private GstScreenCapture(string name, VideoCodec codec, Pipeline pipeline, ScreenEncodingBranch.Result branch,
        IDisposable? resource, ILogger logger, int framerate, Func<double> sourceRate)
    {
        _name = name;
        _codec = codec;
        _pipeline = pipeline;
        _branch = branch;
        _resource = resource;
        _logger = logger;

        Description = $"{branch.Encoder.ToLaunchString()}{(branch.IsH264High ? " (H.264 High)" : "")}, scaled on {branch.Scaler}";
        _onEncodedFrame = branch.IsH264High ? OnHighFrame : OnEncodedFrame;
        _keyFrames = new KeyFrameRequests(() => GstEncodedNative.RequestKeyFrame(branch.Encoded));
        _stats = new ScreenCaptureStats(branch, sourceRate);

        // Right after the valve, so a picture left out is neither queued nor converted
        if (framerate > ScreenEncodingBranch.PreviewMaxFramerate)
        {
            using var valve = branch.Bin.GetByName(ScreenEncodingBranch.PreviewValveName);
            if (valve != null)
                GstFrameLimiter.Attach(valve, "src")?.SetFramerate(ScreenEncodingBranch.PreviewMaxFramerate);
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
        var created = new StrongBox<GstScreenCapture?>();
        var source = VideoSourceFactory.Create(input, settings.Framerate,
            exception =>
            {
                LogCaptureFailed(logger, exception, name);

                if (exception is CaptureStoppedException)
                    Volatile.Read(ref created.Value)?.Fail(exception);
            },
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

        var capture = new GstScreenCapture(name, codec, pipeline, branch, source.Resource, logger, settings.Framerate,
            () => Volatile.Read(ref sourceRate.Value))
        {
            _isCamera = input is CameraVideoInput,
            _isPortalSource = input is PipeWireVideoInput,
            _targetKbps = settings.EffectiveBitrateKbps
        };
        Volatile.Write(ref created.Value, capture);
        return capture;
    }

    public bool Start()
    {
        lock (_lock)
        {
            if (_isDisposed || _bus != null)
                return false;

            _bus = new GstBusWatcher(_pipeline.GetBus(), GstFailure.Types, OnMessage,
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
                (kind, _) =>
                {
                    var reason = $"Cannot deliver {kind} capture preview.";
                    LogPreviewFrameFailed(_logger, new InvalidOperationException(reason), _name);
                    VideoSurfaceSupport.ReportFailure(VideoSurfaceKinds.DmaBuf, reason);
                });

            if (_pipeline.SetState(State.Playing) == StateChangeReturn.Failure)
            {
                _bus.Drain(failure =>
                {
                    LogPipelineMessage(_logger, _name, failure);
                    if (failure.IsError)
                        _startFailure ??= Describe(failure);
                });
                LogStartFailed(_logger, _name);
                return false;
            }
        }

        if (_isCamera && (!_firstPicture.Task.Wait(TimeSpan.FromSeconds(5)) || !_firstPicture.Task.Result))
        {
            _startFailure ??= "No picture from the camera in 5 seconds";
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
                if (!_keyFrames.OnMade())
                    LogUnaskedKeyFrame(_logger, _name, frame.Length,
                        _lastBitrateChange == 0 ? null : (long)Stopwatch.GetElapsedTime(_lastBitrateChange).TotalMilliseconds);
            }
        }
        else if (_keyFrames.IsDeferred)
        {
            lock (_lock)
            {
                if (!_isDisposed)
                    _keyFrames.RetryDeferred();
            }
        }

        // The first frame starts the count, so the setup of the pipeline is not counted as time
        // the encoder put out nothing
        if (_rateStart == 0)
            _rateStart = Stopwatch.GetTimestamp();

        _encodedFrames++;
        _stats.Count(frame);
        GovernFramerate(frame);

        if (Stopwatch.GetElapsedTime(_rateStart) >= RateInterval)
        {
            int requests, merged, unasked;

            lock (_lock)
            {
                (requests, merged, unasked) = _keyFrames.Take();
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
            !governor.OnFrame(Stopwatch.GetElapsedTime(_started), frame.Length, frame.IsKeyFrame, Volatile.Read(ref _targetKbps)))
            return;

        _frameLimiter!.SetFramerate(governor.IsLimited ? governor.Limit : null);
        LogFramerateLimit(_logger, _name, governor.Limit, governor.IsLimited, Volatile.Read(ref _targetKbps));
    }

    public EncoderPerf? TakePerf() => _stats.Take(Volatile.Read(ref _targetKbps), _frameLimiter?.TakeDropped() ?? 0);

    // Under the lock: the reader disposes the wrapper of the sink when it stops
    public void RequestKeyFrame(bool isUrgent = false)
    {
        lock (_lock)
        {
            if (!_isDisposed)
                _keyFrames.Request(isUrgent);
        }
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
        var failure = GstFailure.From(message);
        LogPipelineMessage(_logger, _name, failure);

        if (!failure.IsError)
            return;

        _firstPicture.TrySetResult(false);

        // A camera without a picture yet fails to start instead
        if (_isCamera && !_firstPicture.Task.Result)
        {
            _startFailure ??= Describe(failure);
            return;
        }

        if (!_isPortalSource || failure.IsFromBin(_branch.Bin.GetName() ?? ""))
            Fail(new InvalidOperationException(Describe(failure), new GstPipelineException("The capture failed", failure)));
    }

    // Named by the element that failed, such as GstVaH264Enc, so the user is told which one
    private static string Describe(GstFailure failure) =>
        $"{failure.Source.Split('/')[^1].Split(':')[0]}: {failure.Message}";

    // One error of a pipeline brings others after it
    private void Fail(Exception exception)
    {
        if (Interlocked.Exchange(ref _isFailed, 1) == 0)
            Failed?.Invoke(exception);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
        }

        _stats.Dispose();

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
