using Client.GStreamer.Loader;
using System.Globalization;
using System.Runtime.InteropServices;
using Client.Application.Ports;
using Client.GStreamer.Interop;
using Gst;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Task = System.Threading.Tasks.Task;
using Uri = System.Uri;

namespace Client.GStreamer.Video;

/// <summary>
/// Plays video files and streams, one at a time, each once: the picture into a <see cref="RawVideoInput"/>, scaled to
/// its size with black borders where the shape differs, and the sound into a <see cref="PcmAudioInput"/>. Whatever
/// GStreamer decodes, from a path or a URI such as http or https. Played in real time by the clock of the pipeline,
/// the picture and the sound together.
/// </summary>
/// <remarks>
/// Show the picture as a screen and give the sound as the sound of that screen to keep it stereo; as a camera, the
/// sound goes as the voice. A file without a picture plays its sound alone, and one without a sound its picture
/// alone. The last picture stays on the input once a file ended. Loads GStreamer at the first <see cref="PlayAsync"/> where it is not:
/// <see cref="GStreamerRuntime.Load"/> chooses the runtime.
/// </remarks>
public sealed partial class VideoPlayer : IDisposable
{
    private const string PictureSinkName = "picture";
    private const string SoundSinkName = "sound";

    private static readonly ClockTime PollTimeout = ClockTime.FromNanoseconds(100_000_000);

    private readonly RawVideoInput? _picture;
    private readonly PcmAudioInput? _sound;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private CancellationTokenSource? _current;
    private Pipeline? _pipeline;
    private double _volume = 1;
    private bool _isPaused;
    private bool _isDisposed;

    /// <param name="picture">Where the picture goes, or null to leave it out.</param>
    /// <param name="sound">Where the sound goes, or null to leave it out.</param>
    public VideoPlayer(RawVideoInput? picture, PcmAudioInput? sound, ILogger<VideoPlayer>? logger = null)
    {
        if (picture == null && sound == null)
            throw new ArgumentException("A player needs somewhere to put the picture or the sound");

        _picture = picture;
        _sound = sound;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>The gain of the sound, 1 keeps it as it is; at once.</summary>
    public double Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Max(0, value));
    }

    public bool IsPaused
    {
        get
        {
            lock (_lock)
                return _isPaused;
        }
    }

    /// <summary>What is played now, as it was given, or null.</summary>
    public string? Current { get; private set; }

    /// <summary>
    /// Plays <paramref name="source"/> to its end. Another one playing is stopped first.
    /// </summary>
    /// <param name="source">A path, or a URI GStreamer reads: file, http, https and so on.</param>
    /// <returns>
    /// Completes once all of it played. Canceled by <paramref name="cancellationToken"/>, <see cref="Stop"/> or the
    /// next <see cref="PlayAsync"/>.
    /// </returns>
    /// <exception cref="InvalidOperationException">GStreamer cannot be loaded, or could not read or decode it.</exception>
    public Task PlayAsync(string source, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        GStreamerRuntime.EnsureLoaded();

        CancellationTokenSource current;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _current?.Cancel();
            _current = current = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _isPaused = false;
            Current = source;
        }

        // The pipeline is watched on a thread of its own
        return Task.Factory.StartNew(() => Play(source, current), current.Token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .ContinueWith(task =>
            {
                lock (_lock)
                {
                    if (_current == current)
                    {
                        _current = null;
                        Current = null;
                    }
                }

                current.Dispose();
                task.GetAwaiter().GetResult();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Holds the picture and the sound until <see cref="Resume"/>.</summary>
    public void Pause() => SetPaused(true);

    public void Resume() => SetPaused(false);

    /// <summary>Stops what plays and drops the sound the input holds of it.</summary>
    public void Stop()
    {
        lock (_lock)
            _current?.Cancel();

        _sound?.Clear();
    }

    private void SetPaused(bool isPaused)
    {
        lock (_lock)
        {
            _isPaused = isPaused;
            _pipeline?.SetState(isPaused ? State.Paused : State.Playing);
        }
    }

    private void Play(string source, CancellationTokenSource current)
    {
        var cancellationToken = current.Token;
        using var pipeline = Pipeline.New($"player_{Environment.TickCount64}");
        using var decoder = ElementFactory.Make("uridecodebin", "decoder")
                            ?? throw new InvalidOperationException("The runtime has no uridecodebin");
        decoder.SetProperty("uri", ToUri(source));
        CodecParameters.ApplyRequiredInside(decoder);
        pipeline.Add(decoder);

        using var branches = new Branches(this, pipeline, source);
        decoder.PadAdded += branches.OnPadAdded;
        using var bus = pipeline.GetBus();

        try
        {
            lock (_lock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _pipeline = pipeline;

                if (pipeline.SetState(_isPaused ? State.Paused : State.Playing) == StateChangeReturn.Failure)
                    throw new InvalidOperationException($"Cannot play {source}");
            }

            LogStarted(source);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (branches.Failure is { } failure)
                    throw new InvalidOperationException($"Cannot play {source}: {failure.Message}", failure);

                using var message = bus.TimedPopFiltered(PollTimeout, MessageType.Eos | MessageType.Error);

                if (message?.Type == MessageType.Eos)
                {
                    LogFinished(source);
                    return;
                }

                if (message?.Type == MessageType.Error)
                {
                    var (error, debug) = message.ParseError();
                    LogFailed(source, error.Message, debug);
                    throw new InvalidOperationException($"Cannot play {source}: {error.Message}");
                }
            }
        }
        finally
        {
            lock (_lock)
                if (_pipeline == pipeline)
                    _pipeline = null;

            decoder.PadAdded -= branches.OnPadAdded;

            // The readers stop before their sinks shut down
            branches.Dispose();
            pipeline.SetState(State.Null);
        }
    }

    private void OnPicture(Sample sample)
    {
        if (_picture == null)
            return;

        using var buffer = sample.GetBuffer();

        if (buffer == null)
            return;

        using var map = buffer.Map(MapFlags.Read);
        var data = map.Span;

        if (data.Length == _picture.FrameSize)
            _picture.WriteFrame(data);
        else if (_picture.Format == RawVideoFormat.I420)
            _picture.WriteFrame(PackI420(data, _picture.Width, _picture.Height));
    }

    private void OnSound(Sample sample)
    {
        if (_sound == null)
            return;

        using var buffer = sample.GetBuffer();

        if (buffer == null)
            return;

        using var map = buffer.Map(MapFlags.Read);
        var samples = MemoryMarshal.Cast<byte, short>(map.Span).ToArray();
        var volume = Volume;

        if (volume != 1)
            for (var index = 0; index < samples.Length; index++)
                samples[index] = (short)Math.Clamp((int)(samples[index] * volume), short.MinValue, short.MaxValue);

        // The clock of the pipeline paces the sound already: what does not fit is the host clearing the input
        _sound.Write(samples);
    }

    /// <summary>
    /// The planes of an I420 picture as GStreamer lays them out by default, rows rounded up to 4 bytes, packed
    /// tightly.
    /// </summary>
    internal static byte[] PackI420(ReadOnlySpan<byte> data, int width, int height)
    {
        var packed = new byte[width * height * 3 / 2];
        var lumaStride = (width + 3) & ~3;
        var chromaWidth = width / 2;
        var chromaStride = (chromaWidth + 3) & ~3;
        var chromaHeight = height / 2;
        var source = 0;
        var target = 0;

        foreach (var (rowWidth, stride, rows) in new[]
                 {
                     (width, lumaStride, height), (chromaWidth, chromaStride, chromaHeight),
                     (chromaWidth, chromaStride, chromaHeight)
                 })
        {
            for (var row = 0; row < rows && source + rowWidth <= data.Length; row++)
            {
                data.Slice(source, rowWidth).CopyTo(packed.AsSpan(target));
                source += stride;
                target += rowWidth;
            }
        }

        return packed;
    }

    private static string ToUri(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile
            ? uri.AbsoluteUri
            : new Uri(Path.GetFullPath(source)).AbsoluteUri;

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
            _current?.Cancel();
        }
    }

    /// <summary>
    /// The branches of one play: the first picture and the first sound the decoder finds, each to its input; any
    /// other stream to nowhere.
    /// </summary>
    private sealed class Branches(VideoPlayer player, Pipeline pipeline, string source) : IDisposable
    {
        private readonly Lock _lock = new();
        private readonly List<AppSinkReader> _readers = [];
        private bool _hasPicture;
        private bool _hasSound;
        private bool _isDisposed;

        public Exception? Failure { get; private set; }

        public void OnPadAdded(object? sender, Element.PadAddedSignalArgs args)
        {
            var pad = args.NewPad;

            try
            {
                using var caps = pad.GetCurrentCaps() ?? pad.QueryCaps(null);
                string name;

                using (var structure = caps.GetSize() > 0 ? caps.GetStructure(0) : null)
                    name = structure?.GetName() ?? "";

                string description;
                string? sinkName = null;
                Action<Sample>? onSample = null;

                lock (_lock)
                {
                    if (_isDisposed)
                        return;

                    if (name.StartsWith("video/", StringComparison.Ordinal) && player._picture is { } picture && !_hasPicture)
                    {
                        _hasPicture = true;
                        (description, sinkName, onSample) = (PictureBranch(picture), PictureSinkName, player.OnPicture);
                    }
                    else if (name.StartsWith("audio/", StringComparison.Ordinal) && player._sound is { } sound && !_hasSound)
                    {
                        _hasSound = true;
                        (description, sinkName, onSample) = (SoundBranch(sound), SoundSinkName, player.OnSound);
                    }
                    else
                    {
                        // Another stream, or one nobody takes: played to nowhere, so the pipeline still ends
                        description = "fakesink sync=true async=false";
                    }
                }

                var bin = Global.ParseBinFromDescription(description, true)
                          ?? throw new InvalidOperationException($"Cannot create \"{description}\"");
                pipeline.Add(bin);

                if (sinkName != null && onSample != null && bin.GetByName(sinkName) is { } sink)
                {
                    var reader = new AppSinkReader(sink, $"player_{sinkName}", onSample,
                        exception => player.LogSampleFailed(exception, source));

                    lock (_lock)
                        _readers.Add(reader);
                }

                bin.SyncStateWithParent();

                using var input = bin.GetStaticPad("sink")
                                  ?? throw new InvalidOperationException($"\"{description}\" takes no input");
                var linked = pad.Link(input);

                if (linked != PadLinkReturn.Ok)
                    throw new InvalidOperationException($"\"{description}\" does not take {caps}: {linked}");
            }
            catch (Exception exception)
            {
                Failure ??= exception;
            }
            finally
            {
                pad.Dispose();
            }
        }

        private static string PictureBranch(RawVideoInput picture) => string.Format(CultureInfo.InvariantCulture,
            "queue max-size-buffers=4 ! videoconvert ! videoscale add-borders=true ! videorate ! " +
            "video/x-raw,format={0},width={1},height={2},framerate={3}/1,pixel-aspect-ratio=1/1 ! " +
            "appsink name=" + PictureSinkName + " sync=true max-buffers=2 drop=true",
            picture.Format switch { RawVideoFormat.Rgba => "RGBx", RawVideoFormat.I420 => "I420", _ => "BGRx" },
            picture.Width, picture.Height, picture.Framerate);

        private static string SoundBranch(PcmAudioInput sound) => string.Format(CultureInfo.InvariantCulture,
            "queue ! audioconvert ! audioresample ! " +
            "audio/x-raw,format=S16LE,rate={0},channels={1},layout=interleaved ! " +
            "appsink name=" + SoundSinkName + " sync=true max-buffers=8 drop=false",
            PcmAudioInput.SampleRate, sound.Channels);

        public void Dispose()
        {
            AppSinkReader[] readers;

            lock (_lock)
            {
                _isDisposed = true;
                readers = _readers.ToArray();
                _readers.Clear();
            }

            foreach (var reader in readers)
                reader.Dispose();
        }
    }

    [LoggerMessage(LogLevel.Information, "Playing the video {Source}")]
    private partial void LogStarted(string source);

    [LoggerMessage(LogLevel.Information, "Played the video {Source} to its end")]
    private partial void LogFinished(string source);

    [LoggerMessage(LogLevel.Warning, "Cannot play the video {Source}: {Message} ({Debug})")]
    private partial void LogFailed(string source, string message, string? debug);

    [LoggerMessage(LogLevel.Warning, "A sample of the video {Source} could not be handed on")]
    private partial void LogSampleFailed(Exception exception, string source);
}
