using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Microsoft.Extensions.Logging;

namespace Client.TestBot;

/// <summary>
/// Writes what a bad network did to the voices one bot hears, a JSON object per line: every silence longer than
/// <see cref="ShortestGap"/>, the states of the coordinator and of the transport, and the statistics of each voice.
/// Meant for speakers that never fall silent themselves. The threads that report only queue a line: the file is
/// written by a task of its own.
/// </summary>
internal sealed partial class VoiceLog : IAsyncDisposable
{
    /// <summary>A voice comes in pieces of 10 ms, and a late one alone is not a silence.</summary>
    private static readonly TimeSpan ShortestGap = TimeSpan.FromMilliseconds(60);

    // About -50 dBFS: far below the voice of a bot, above the comfort noise
    private const double AudibleLevel = 100;

    private readonly Channel<string> _lines =
        Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<int, TimeSpan> _lastHeard = [];
    private readonly Lock _lastHeardLock = new();
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly long _startedTimestamp = Stopwatch.GetTimestamp();
    private readonly ILogger<VoiceLog> _logger;
    private readonly string _path;
    private readonly Task _writing;

    public VoiceLog(string path, ILogger<VoiceLog> logger)
    {
        _path = Path.GetFullPath(path);
        _logger = logger;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        _writing = Task.Run(WriteAsync);
    }

    // The clock of the machine may be set while the bot runs, and a silence must not grow by that
    private TimeSpan Elapsed => Stopwatch.GetElapsedTime(_startedTimestamp);

    public void Joined(int ownUserId) => Add("joined", json => json.WriteNumber("user", ownUserId));

    public void CoordinatorChanged(CoordinatorState state) =>
        Add("coordinator", json => json.WriteString("state", state.ToString()));

    /// <param name="isNewTransport">The session joined again, rather than got over the trouble by itself.</param>
    public void TransportChanged(HybridSessionState state, bool isNewTransport) => Add("transport", json =>
    {
        json.WriteString("state", state.ToString());
        json.WriteBoolean("isNew", isNewTransport);
    });

    public void Closed(string reason) => Add("closed", json => json.WriteString("reason", reason));

    /// <summary>Notes 10 ms of a voice; on the audio thread, which must not wait.</summary>
    public void Hear(int userId, ReadOnlySpan<short> samples, int sampleRate, int channels)
    {
        if (!IsAudible(samples))
            return;

        var now = Elapsed;
        TimeSpan last;

        lock (_lastHeardLock)
        {
            var isKnown = _lastHeard.TryGetValue(userId, out last);
            _lastHeard[userId] = now;

            if (!isKnown)
                last = now;
        }

        if (last == now)
            Add("heard", json => json.WriteNumber("user", userId));
        else if (now - last >= ShortestGap)
            AddGap(userId, last, now, isOver: true);
    }

    public void Measured(MediaPerfReport report)
    {
        foreach (var (userId, voice) in report.Voices)
            Add("voice", json =>
            {
                json.WriteNumber("user", userId);
                json.WriteNumber("windowMs", Math.Round(report.Window.TotalMilliseconds));
                json.WriteNumber("packets", voice.Packets);
                json.WriteNumber("fecPackets", voice.FecPackets);
                json.WriteNumber("lossPercent", Math.Round(voice.LossPercent, 2));
                json.WriteNumber("concealedPercent", Math.Round(voice.ConcealedPercent, 2));
                json.WriteNumber("jitterMs", Math.Round(voice.JitterMs, 1));
                json.WriteNumber("bufferMs", Math.Round(voice.JitterBufferMs, 1));
                json.WriteNumber("kbps", Math.Round(voice.BitrateKbps, 1));
            });

        if (report.Network is { } network)
            Add("network", json =>
            {
                WriteOptional(json, "rttMs", network.RoundTripMs);
                WriteOptional(json, "availableKbps", network.AvailableOutgoingKbps);
                WriteOptional(json, "sentKbps", network.SentKbps);
                WriteOptional(json, "receivedKbps", network.ReceivedKbps);

                if (network.IsOverTcp is { } isOverTcp)
                    json.WriteBoolean("isOverTcp", isOverTcp);
            });
    }

    /// <summary>Writes the silences that still last, and what is queued.</summary>
    public async ValueTask DisposeAsync()
    {
        var now = Elapsed;

        lock (_lastHeardLock)
        {
            foreach (var (userId, last) in _lastHeard)
                if (now - last >= ShortestGap)
                    AddGap(userId, last, now, isOver: false);

            _lastHeard.Clear();
        }

        _lines.Writer.TryComplete();
        await _writing;
    }

    private static bool IsAudible(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty)
            return false;

        double sum = 0;

        foreach (var sample in samples)
            sum += (double)sample * sample;

        return Math.Sqrt(sum / samples.Length) >= AudibleLevel;
    }

    private static void WriteOptional(Utf8JsonWriter json, string name, double? value)
    {
        if (value is { } number)
            json.WriteNumber(name, Math.Round(number, 1));
    }

    private void AddGap(int userId, TimeSpan from, TimeSpan to, bool isOver) => Add("gap", json =>
    {
        json.WriteNumber("user", userId);
        json.WriteNumber("from", ToUnixMilliseconds(from));
        json.WriteNumber("ms", Math.Round((to - from).TotalMilliseconds));
        json.WriteBoolean("isOver", isOver);
    });

    private long ToUnixMilliseconds(TimeSpan elapsed) => (_started + elapsed).ToUnixTimeMilliseconds();

    private void Add(string name, Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();

        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteNumber("time", ToUnixMilliseconds(Elapsed));
            json.WriteString("event", name);
            write(json);
            json.WriteEndObject();
        }

        _lines.Writer.TryWrite(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    private async Task WriteAsync()
    {
        try
        {
            // Flushed line by line: a bot that is killed leaves what it saw
            await using var file = new StreamWriter(_path) { AutoFlush = true };

            await foreach (var line in _lines.Reader.ReadAllAsync())
                await file.WriteLineAsync(line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogWriteFailed(exception, _path);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Writing the voice log {Path} failed")]
    private partial void LogWriteFailed(Exception exception, string path);
}
