using System.Globalization;
using System.Runtime.InteropServices;
using Client.GStreamer.Loader;
using Client.Application.Ports;
using Client.GStreamer.Interop;
using Gst;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Task = System.Threading.Tasks.Task;
using Uri = System.Uri;

namespace Client.GStreamer.Audio;

/// <summary>
/// Plays files and streams into a <see cref="PcmAudioInput"/>, one at a time, each once: whatever GStreamer
/// decodes (wav, mp3, ogg, flac, the sound of a video), from a path or a URI such as http, https or an HLS playlist. Decoded as it
/// plays, held to real time by the buffer of the input, so a long file or an endless stream takes no memory.
/// </summary>
/// <remarks>
/// A queue of tracks is a loop of <see cref="PlayAsync"/>. Pausing stops the decoding; what the input holds
/// already, up to its <see cref="PcmAudioInput.BufferLength"/>, still goes out. Loads GStreamer at the first
/// <see cref="PlayAsync"/> where it is not: <see cref="GStreamerRuntime.Load"/> chooses the runtime.
/// </remarks>
public sealed partial class AudioPlayer : IDisposable
{
    private const string SinkName = "samples";

    // The sink holds the decoder back once it has a few pieces, so it decodes only as fast as they are written
    private static readonly string Description = string.Format(CultureInfo.InvariantCulture,
        "uridecodebin name=decoder ! audioconvert ! audioresample ! " +
        "audio/x-raw,format=S16LE,rate={0},channels={{0}},layout=interleaved ! " +
        "appsink name=" + SinkName + " max-buffers=4 drop=false sync=false", PcmAudioInput.SampleRate);

    private static readonly ClockTime PollTimeout = ClockTime.FromNanoseconds(100_000_000);

    private readonly PcmAudioInput _output;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private readonly ManualResetEventSlim _resumed = new(true);
    private CancellationTokenSource? _current;
    private double _volume = 1;
    private bool _isDisposed;

    public AudioPlayer(PcmAudioInput output, ILogger<AudioPlayer>? logger = null)
    {
        _output = output;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>The gain of what is played from now on, 1 keeps it as it is.</summary>
    public double Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Max(0, value));
    }

    public bool IsPaused => !_resumed.IsSet;

    /// <summary>What is played now, as it was given, or null.</summary>
    public string? Current { get; private set; }

    /// <summary>
    /// Plays <paramref name="source"/> to its end. Another one playing is stopped first.
    /// </summary>
    /// <param name="source">A path, or a URI GStreamer reads: file, http, https and so on.</param>
    /// <returns>
    /// Completes once all of it is decoded and written; the input still holds the last moment of it, and its
    /// <see cref="PcmAudioInput.Drained"/> tells when that went out too. Canceled by <paramref name="cancellationToken"/>,
    /// <see cref="Stop"/> or the next <see cref="PlayAsync"/>.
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
            Current = source;
        }

        _resumed.Set();

        // The pipeline is driven on a thread of its own: pulling waits on the decoder
        return Task.Factory.StartNew(() => Play(source, current.Token), current.Token,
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

    /// <summary>Stops decoding until <see cref="Resume"/>.</summary>
    public void Pause() => _resumed.Reset();

    public void Resume() => _resumed.Set();

    /// <summary>Stops what plays and drops what the input holds of it.</summary>
    public void Stop()
    {
        lock (_lock)
            _current?.Cancel();

        _resumed.Set();
        _output.Clear();
    }

    private void Play(string source, CancellationToken cancellationToken)
    {
        var uri = ToUri(source);
        using var pipeline = (Pipeline)Global.ParseLaunch(string.Format(CultureInfo.InvariantCulture, Description,
            _output.Channels));

        using (var decoder = pipeline.GetByName("decoder"))
            decoder?.SetProperty("uri", uri);

        using var sink = pipeline.GetByName(SinkName)
                         ?? throw new InvalidOperationException("The sink of the player is missing");
        using var bus = pipeline.GetBus();

        try
        {
            if (pipeline.SetState(State.Playing) == StateChangeReturn.Failure)
                throw Failed(source, bus.TakeError());

            LogStarted(source);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!_resumed.IsSet)
                {
                    _resumed.Wait(cancellationToken);
                    continue;
                }

                using (var sample = GstApp.TryPullSample(sink, PollTimeout.Nanoseconds))
                {
                    if (sample != null)
                    {
                        Write(sample, cancellationToken);
                        continue;
                    }
                }

                // No sample: the end, a failure, or a stream that is slow to deliver
                using var message = bus.TimedPopFiltered(ClockTime.FromNanoseconds(0), MessageType.Eos | MessageType.Error);

                if (message?.Type == MessageType.Eos)
                {
                    LogFinished(source);
                    return;
                }

                if (message?.Type == MessageType.Error)
                {
                    throw Failed(source, GstFailure.From(message));
                }
            }
        }
        finally
        {
            pipeline.SetState(State.Null);
        }
    }

    private GstPipelineException Failed(string source, GstFailure? failure)
    {
        if (failure != null)
            LogFailed(source, failure);

        return new GstPipelineException($"Cannot play {source}", failure);
    }

    private void Write(Sample sample, CancellationToken cancellationToken)
    {
        using var buffer = sample.GetBuffer();

        if (buffer == null)
            return;

        using var map = buffer.Map(MapFlags.Read);
        var samples = MemoryMarshal.Cast<byte, short>(map.Span).ToArray();
        var volume = Volume;

        if (volume != 1)
            for (var index = 0; index < samples.Length; index++)
                samples[index] = (short)Math.Clamp((int)(samples[index] * volume), short.MinValue, short.MaxValue);

        // On the thread of the player, which may wait: only the decoder waits with it
        _output.WriteAsync(samples, cancellationToken).AsTask().GetAwaiter().GetResult();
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

        _resumed.Set();
    }

    [LoggerMessage(LogLevel.Information, "Playing {Source}")]
    private partial void LogStarted(string source);

    [LoggerMessage(LogLevel.Information, "Played {Source} to its end")]
    private partial void LogFinished(string source);

    [LoggerMessage(LogLevel.Warning, "Cannot play {Source}: {Failure}")]
    private partial void LogFailed(string source, GstFailure failure);
}
