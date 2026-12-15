using System.Globalization;
using System.Text;
using Client.Analyzers.Streams;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;

namespace Client.Avalonia.Controls.Media;

/// <summary>
/// Puts the statistics of a stream into lines: one with the main values and the worst trouble; a card of what a
/// user can make something of; and the details, every measurement by its section.
/// </summary>
internal sealed class StreamPerfLines
{
    private readonly StreamPerfReading _reading;
    private readonly StreamPerfHistory _history;
    private readonly List<StreamPerfLine> _lines = [];

    private StreamPerfLines(StreamPerfReading reading, StreamPerfHistory history)
    {
        _reading = reading;
        _history = history;
    }

    public static IReadOnlyList<StreamPerfLine> Build(StreamPerfReading reading, StreamPerfHistory history,
        DebugSettings settings, bool isExpanded, bool isDetailed)
    {
        var builder = new StreamPerfLines(reading, history);
        builder.AddSummary(isExpanded);

        if (!isExpanded)
            return builder._lines;

        builder.AddCard(settings.ShowMediaPerfGraphs);
        builder._lines.Add(new StreamPerfLine(StreamPerfLineKind.Toggle, Strings.Get("hybrid.screen.perf.details")));

        if (isDetailed)
            builder.AddDetails(settings.MediaPerfSections);

        return builder._lines;
    }

    /// <summary>All of the statistics as text, with what the graphs tell in figures.</summary>
    public static string Report(StreamPerfReading reading, StreamPerfHistory history, DebugSettings settings)
    {
        var text = new StringBuilder();

        foreach (var line in Build(reading, history, settings, true, true))
        {
            switch (line.Kind)
            {
                // The issues follow in full
                case StreamPerfLineKind.Summary:
                    text.AppendLine(line.Label);
                    break;
                case StreamPerfLineKind.Toggle:
                    AppendHistory(text, history);
                    break;
                case StreamPerfLineKind.Header:
                    text.AppendLine().AppendLine(line.Label);
                    break;
                case StreamPerfLineKind.Delay:
                    text.AppendLine(string.Join(" · ", line.Delay!.Stages.Select(stage => Describe(stage.Stage, stage.Ms))));
                    break;
                default:
                    text.AppendLine(line.Value == null ? line.Label : $"{line.Label}: {line.Value}");
                    break;
            }
        }

        return text.ToString().TrimEnd();
    }

    private static void AppendHistory(StringBuilder text, StreamPerfHistory history)
    {
        if (history.Points.Count < 2)
            return;

        text.AppendLine().AppendLine(Strings.Get("hybrid.screen.perf.history"));
        Append("framerate", "fps", "F0", point => point.Fps);
        Append("delay", "ms", "F0", point => point.DelayMs);
        Append("loss", "%", "F1", point => point.Loss);
        Append("bitrate", "kbit/s", "F0", point => point.Kbps);

        void Append(string key, string unit, string format, Func<StreamPerfHistory.Point, double?> select)
        {
            var values = history.Points.Select(select).OfType<double>().ToList();

            if (values.Count == 0)
                return;

            string Figure(double value) => value.ToString(format, CultureInfo.InvariantCulture);

            text.AppendLine($"{Label(key)}: {Figure(values.Min())} / {Figure(values.Average())} / {Figure(values.Max())} {unit}");
        }
    }

    // ---- The line and the card ----

    private void AddSummary(bool isExpanded)
    {
        var parts = new List<string>();

        if (_reading.Framerate is { } fps)
            parts.Add(Invariant($"{fps:F0} fps"));

        if (StreamDelay.Of(_reading.Stream, _reading.Frames) is { } delay)
            parts.Add(Invariant($"{delay.TotalMs:F0} ms"));

        if (_reading.Kbps is { } kbps)
            parts.Add(Bitrate(kbps));

        if (parts.Count == 0 && _reading.Network?.RoundTripMs is { } roundTrip)
            parts.Add(Invariant($"RTT {roundTrip:F0} ms"));

        var worst = StreamIssue.Worst(_reading.Issues);
        var isWaiting = worst == null && !_reading.HasData;
        var waiting = Strings.Get("hybrid.screen.perf.waiting");

        // Frames may be drawn before the first statistics; without them the figures would all be zeros
        var isShown = _reading.HasData || _reading.Framerate > 0 || worst != null && parts.Count > 0;

        // The card names every issue on lines of their own
        _lines.Add(new StreamPerfLine(StreamPerfLineKind.Summary, isShown ? string.Join(" · ", parts) : waiting,
            isExpanded ? null
            : worst != null ? StreamIssueTexts.Short(worst)
            : isWaiting && isShown ? waiting
            : null,
            worst != null ? LevelOf(worst.Severity) : isWaiting ? StreamPerfLevel.Secondary : StreamPerfLevel.Good)
        {
            IsWaiting = isWaiting
        });

        if (isExpanded && isWaiting && isShown)
            _lines.Add(new StreamPerfLine(StreamPerfLineKind.Status, waiting, Level: StreamPerfLevel.Secondary) { IsWaiting = true });
    }

    private void AddCard(bool hasGraphs)
    {
        foreach (var issue in _reading.Issues.OrderByDescending(issue => issue.Severity))
            _lines.Add(new StreamPerfLine(StreamPerfLineKind.Status, StreamIssueTexts.Describe(issue), Level: LevelOf(issue.Severity)));

        if (_reading.Issues.Count == 0 && _reading.HasData)
            _lines.Add(new StreamPerfLine(StreamPerfLineKind.Status, Strings.Get("hybrid.screen.perf.noIssues"), Level: StreamPerfLevel.Good));

        if (StreamCoder.Of(_reading.Stream) is { } coder)
            Pair(coder.IsEncoder ? "encoder" : "decoder", string.Join(" · ", new[]
            {
                coder.Name,
                coder.IsHardware switch
                {
                    true => Strings.Get("hybrid.screen.perf.onGpu"),
                    false => Strings.Get("hybrid.screen.perf.onCpu"),
                    null => null
                },
                _reading.Codec
            }.OfType<string>()));

        // What is drawn of our own stream is a preview, made smaller than what is sent
        if (_reading is { IsOwn: false, PictureSize: { } size })
            Pair("picture", Invariant($"{size.Width}×{size.Height}"));

        // A still screen is sent a few times a second, so a low rate is not a trouble by itself
        if (_reading.Framerate is { } fps)
            Pair("framerate", _reading.IsOwn && _reading.Stream!.Encoder is { } encoder
                    ? Invariant($"{encoder.CapturedPerSecond:F0} → {fps:F0} fps")
                    : Invariant($"{fps:F0} / {_reading.Frames?.ReceivedPerSecond ?? 0:F0} fps"),
                graph: hasGraphs ? Graph(point => point.Fps, 60) : null);

        if (_reading is { IsOwn: false, Frames.Pace: { } pace })
        {
            var count = pace.Stutters.ToString(CultureInfo.InvariantCulture);
            var ms = pace.WorstLateMs.ToString("F0", CultureInfo.InvariantCulture);

            Pair("smoothness", Strings.Format("hybrid.screen.perf.stutters", ("count", count), ("ms", ms)),
                LevelOf(pace.Stutters, StreamThresholds.Stutters));
        }

        if (_reading.LossPercent is { } loss)
            Pair("loss", Invariant($"{loss:F1}%"), LevelOf(loss, StreamThresholds.LossPercent),
                hasGraphs ? Graph(point => point.Loss, 10, StreamThresholds.LossPercent.Warning) : null);

        if (_reading.Kbps is { } kbps)
            Pair("bitrate", Bitrate(kbps), graph: hasGraphs ? Graph(point => point.Kbps, 2000) : null);

        if (StreamDelay.Of(_reading.Stream, _reading.Frames) is { } delay)
        {
            Pair("delay", Invariant($"{delay.TotalMs:F0} ms"), graph: hasGraphs ? Graph(point => point.DelayMs, 200) : null);
            _lines.Add(new StreamPerfLine(StreamPerfLineKind.Delay, "") { Delay = delay });
        }
    }

    private StreamPerfGraph? Graph(Func<StreamPerfHistory.Point, double?> select, double top, double? warning = null)
    {
        var points = _history.Points.Select(point => (point.At, select(point))).ToList();

        return points.Count(point => point.Item2 != null) > 1
            ? new StreamPerfGraph(points, RoundUp(points.Max(point => point.Item2) ?? 0, top), warning)
            : null;
    }

    // The scale grows by steps, so that it holds still while the value moves
    private static double RoundUp(double max, double top)
    {
        while (top < max)
            top *= 2;

        return top;
    }

    /// <summary>A stage of the delay with how long it took.</summary>
    public static string Describe(StreamDelayStage stage, double ms) => Invariant($"{StageName(stage)} {ms:0.#}");

    private static string StageName(StreamDelayStage stage) => Strings.Get("hybrid.screen.perf.stage." + stage switch
    {
        StreamDelayStage.Receive => "receive",
        StreamDelayStage.DecoderQueue => "decoderQueue",
        StreamDelayStage.Decode => "decode",
        StreamDelayStage.Present => "present",
        StreamDelayStage.Encode => "encode",
        StreamDelayStage.SendQueue => "sendQueue",
        _ => "pacer"
    });

    // ---- The details ----

    private void AddDetails(MediaPerfSections sections)
    {
        var stream = _reading.Stream;

        if (sections.HasFlag(MediaPerfSections.Network) && _reading.Network is { } network)
            AddNetwork(network);

        if (sections.HasFlag(MediaPerfSections.Transport))
        {
            if (stream?.Receive is { } receive)
                AddReceive(receive);

            if (stream?.Send is { } send)
                AddSend(send);
        }

        if (sections.HasFlag(MediaPerfSections.Codec))
        {
            if (stream?.Encoder is { } encoder)
                AddEncoder(encoder);

            if (stream?.Decoder is { } decoder)
                AddDecoder(decoder);
            else if (stream?.Receive is { DecoderImplementation: { } implementation } peerDecoded)
                AddPeerDecoder(implementation, peerDecoded);
        }

        if (sections.HasFlag(MediaPerfSections.Render) && _reading.Frames is { } shown)
            AddRender(shown);

        if (sections.HasFlag(MediaPerfSections.Audio) && stream?.Audio is { } audio)
            AddAudio(audio);

        AddMemory();
    }

    private void AddNetwork(NetworkPerf network)
    {
        Header("network");
        Pair("rtt", Ms(network.RoundTripMs), LevelOf(network.RoundTripMs, StreamThresholds.RoundTripMs));

        if (network.AvailableOutgoingKbps is { } estimate)
            Pair("estimate", Bitrate(estimate));

        if (network is { SentKbps: { } sent, ReceivedKbps: { } received })
            Pair("traffic", $"↑ {Bitrate(sent)}  ↓ {Bitrate(received)}");

        var protocol = network.IsOverTcp switch
        {
            true => "TCP",
            false => "UDP",
            null => null
        };

        if (protocol != null || network.LocalCandidate != null)
            Pair("route", string.Join(" ", new[]
            {
                protocol,
                network.LocalCandidate != null ? $"{network.LocalCandidate} → {network.RemoteCandidate ?? "?"}" : null
            }.OfType<string>()), network.IsOverTcp == true ? StreamPerfLevel.Warning : StreamPerfLevel.Normal);
    }

    // A packet that is sent again in time is not lost, so the loss alone hides them
    private static string AskedAgain(VideoReceivePerf? receive) =>
        receive is { Nacks: > 0 } ? Invariant($" · NACK {receive.Nacks}") : "";

    private void AddReceive(VideoReceivePerf receive)
    {
        Header("transport");
        Pair("bitrate", receive.Width > 0
            ? $"{Bitrate(receive.BitrateKbps)} · {receive.Width}×{receive.Height}"
            : Bitrate(receive.BitrateKbps));
        Pair("loss", Invariant($"{receive.LossPercent:F1}% · {receive.Packets} pkt") + AskedAgain(receive),
            LevelOf(receive.LossPercent, StreamThresholds.LossPercent));
        Pair("jitter", Ms(receive.JitterMs));
        Pair("jitterBuffer", receive.JitterBufferTargetMs is { } target
                ? Invariant($"{receive.JitterBufferMs:F0} / {target:F0} ms")
                : Ms(receive.JitterBufferMs),
            LevelOf(receive.JitterBufferMs, StreamThresholds.BufferMs));
        Pair("assembly", Invariant($"{receive.AssemblyMs:F1} ms"));
        Pair("processing", Ms(receive.ProcessingMs));

        if (receive.WaitMs is { IsEmpty: false } wait)
            Pair("inLibWebRTC", Timing(wait), LevelOf(wait.AverageMs, StreamThresholds.BufferMs));

        if (receive.HandoffMs is { IsEmpty: false } handoff)
            Pair("handoff", Timing(handoff), LevelOf(handoff.MaxMs, new Threshold(5, 20)));

        Pair("frames", Invariant($"{receive.ReceivedPerSecond:F0} → {receive.DecodedPerSecond:F0} fps") +
                       (receive.Dropped > 0 ? Invariant($" · −{receive.Dropped}") : ""),
            receive.Dropped > 0 ? StreamPerfLevel.Warning : StreamPerfLevel.Normal);
        Pair("freezes", Invariant($"{receive.Freezes} · {receive.FreezeMs:F0} ms"),
            receive.Freezes > 0 ? StreamPerfLevel.Bad : StreamPerfLevel.Normal);
        Pair("requests", Invariant($"{receive.Nacks} / {receive.Plis} / {receive.Firs}"),
            receive.Plis + receive.Firs > 0 ? StreamPerfLevel.Warning : StreamPerfLevel.Normal);
        Pair("keyFrames", receive.KeyFrames.ToString(CultureInfo.InvariantCulture));
    }

    private void AddSend(VideoSendPerf send)
    {
        Header("transport");
        Pair("bitrate", send.TargetKbps is { } target
            ? $"{Bitrate(send.BitrateKbps)} / {Bitrate(target)}"
            : Bitrate(send.BitrateKbps));
        Pair("frames", Invariant($"{send.SentPerSecond:F0} fps"));

        if (send.LossPercent is { } loss)
            Pair("loss", Invariant($"{loss:F1}%"), LevelOf(loss, StreamThresholds.LossPercent));

        if (send.RoundTripMs is { } roundTrip)
            Pair("rtt", Ms(roundTrip), LevelOf(roundTrip, StreamThresholds.RoundTripMs));

        Pair("pacer", Invariant($"{send.PacerMs:F1} ms"), LevelOf(send.PacerMs, StreamThresholds.PacerMs));

        if (send.QueueMs is { IsEmpty: false } queue)
            Pair("queue", Timing(queue), LevelOf(queue.AverageMs, new Threshold(10, 50)));

        if (send.Skipped is { } skipped)
            Pair("skipped", skipped.ToString(CultureInfo.InvariantCulture), skipped > 0 ? StreamPerfLevel.Warning : StreamPerfLevel.Normal);

        Pair("resent", send.Retransmitted.ToString(CultureInfo.InvariantCulture));
        Pair("requests", Invariant($"{send.Nacks} / {send.Plis} / {send.Firs}"),
            send.Plis + send.Firs > 0 ? StreamPerfLevel.Warning : StreamPerfLevel.Normal);

        if (send.HugeFrames > 0)
            Pair("huge", send.HugeFrames.ToString(CultureInfo.InvariantCulture), StreamPerfLevel.Warning);

        if (send.QualityLimitation is { } limitation)
            Pair("limited", limitation, limitation == "none" ? StreamPerfLevel.Normal : StreamPerfLevel.Warning);
    }

    private void AddEncoder(EncoderPerf encoder)
    {
        Header("encoder");
        Text($"{encoder.Element} · {encoder.Scaler}", StreamPerfLevel.Secondary);
        Pair("capture", Invariant($"{encoder.CapturedPerSecond:F0} fps"));
        Pair("inOut", Invariant($"{encoder.InputPerSecond:F0} → {encoder.OutputPerSecond:F0} fps"),
            encoder.InputPerSecond > 0 && encoder.OutputPerSecond < encoder.InputPerSecond * StreamThresholds.EncoderOutputShare
                ? StreamPerfLevel.Bad
                : LevelOf(encoder.MissedShare, StreamThresholds.MissedShare));
        Pair("encode", Latency(encoder.EncodeMs));
        Pair("bitrate", $"{Bitrate(encoder.BitrateKbps)} / {Bitrate(encoder.TargetKbps)}");
        Pair("keyFrames", encoder.KeyFrames > 0
            ? Invariant($"{encoder.KeyFrames} · {encoder.MaxKeyFrameBytes / 1024.0:F0} KB")
            : "0");
        Pair("frameBytes", Invariant($"{encoder.AverageFrameBytes / 1024.0:F1} KB"));
    }

    private void AddDecoder(DecoderPerf decoder)
    {
        Header("decoder");
        Text($"{decoder.Element} · {(decoder.IsHardware ? "GPU" : "CPU")}", StreamPerfLevel.Secondary);
        Pair("inOut", Invariant($"{decoder.InputPerSecond:F0} → {decoder.OutputPerSecond:F0} fps"),
            decoder.IsBehind ? StreamPerfLevel.Bad : StreamPerfLevel.Normal);
        // A delay says nothing of keeping up, so it has no colour
        Pair("decode", Latency(decoder.DecodeMs));
        Pair("queue", Invariant($"{decoder.Queued} · max {decoder.MaxQueued}") +
                      (decoder.QueueMs.IsEmpty ? "" : Invariant($" · {decoder.QueueMs.P50Ms:F1} ms")));
        Pair("dropped", decoder.Dropped.ToString(CultureInfo.InvariantCulture),
            decoder.Dropped > 0 ? StreamPerfLevel.Bad : StreamPerfLevel.Normal);
    }

    // libwebrtc decodes itself, as on Android
    private void AddPeerDecoder(string implementation, VideoReceivePerf receive)
    {
        Header("decoder");
        Pair("decodedBy", implementation);

        if (receive.DecodeMs is { } decode)
            Pair("decode", Invariant($"{decode:F1} ms"));
    }

    private const double LateWarningMs = 60;

    private static bool IsTooLate(FrameStats frames) => frames.LateMs > Math.Max(LateWarningMs, frames.RoomMs);

    private void AddRender(FrameStats frames)
    {
        Header("render");
        Pair("shown", Invariant($"{frames.ShownPerSecond:F0} / {frames.ReceivedPerSecond:F0} fps"));
        Pair("dropped", frames.RecentlyDropped.ToString(CultureInfo.InvariantCulture));
        // Against the room the presenter keeps for late frames
        Pair("late", frames.RoomMs > 0 ? Invariant($"{frames.LateMs:F0} / {frames.RoomMs:F0} ms") : Ms(frames.LateMs),
            IsTooLate(frames) ? StreamPerfLevel.Warning : StreamPerfLevel.Normal);

        if (_reading.Route is { } route)
            Text(route, StreamPerfLevel.Secondary);
    }

    private void AddAudio(AudioReceivePerf audio)
    {
        Header("audio");
        Pair("bitrate", Bitrate(audio.BitrateKbps));
        Pair("loss", Invariant($"{audio.LossPercent:F1}%"), LevelOf(audio.LossPercent, StreamThresholds.LossPercent));
        Pair("jitterBuffer", audio.JitterBufferTargetMs is { } target
                ? Invariant($"{audio.JitterBufferMs:F0} / {target:F0} ms")
                : Ms(audio.JitterBufferMs),
            LevelOf(audio.JitterBufferMs, StreamThresholds.BufferMs));
        Pair("concealed", Invariant($"{audio.ConcealedPercent:F1}%"),
            LevelOf(audio.ConcealedPercent, StreamThresholds.ConcealedPercent));
        Pair("stretch", Invariant($"{audio.AcceleratedPercent:F1}% / {audio.DeceleratedPercent:F1}%"));
        Pair("fec", audio.FecPackets.ToString(CultureInfo.InvariantCulture));
    }

    // Of the whole process, not of the stream
    private void AddMemory()
    {
        var memory = ProcessMemory.Read();

        Header("memory");
        Pair("resident", FormatMegabytes(memory.ResidentBytes));
        Pair("gcHeap", $"{FormatMegabytes(memory.HeapBytes)} / {FormatMegabytes(memory.CommittedBytes)}");
        Pair("threads", memory.Threads.ToString(CultureInfo.InvariantCulture));
    }

    private void Header(string key) => _lines.Add(new StreamPerfLine(StreamPerfLineKind.Header, Label(key)));

    private void Text(string text, StreamPerfLevel level) =>
        _lines.Add(new StreamPerfLine(StreamPerfLineKind.Text, text, Level: level));

    private void Pair(string key, string value, StreamPerfLevel level = StreamPerfLevel.Normal, StreamPerfGraph? graph = null) =>
        _lines.Add(new StreamPerfLine(StreamPerfLineKind.Pair, Label(key), value, level) { Graph = graph });

    private static string Label(string key) => Strings.Get($"hybrid.screen.perf.{key}");

    private static StreamPerfLevel LevelOf(double? value, Threshold threshold) =>
        threshold.Of(value) is { } severity ? LevelOf(severity) : StreamPerfLevel.Normal;

    private static StreamPerfLevel LevelOf(StreamIssueSeverity severity) =>
        severity == StreamIssueSeverity.Critical ? StreamPerfLevel.Bad : StreamPerfLevel.Warning;

    private static string Ms(double? value) => value is { } ms ? Invariant($"{ms:F0} ms") : "—";

    private static string Latency(LatencyStats stats) => stats.IsEmpty
        ? "—"
        : Invariant($"{stats.P50Ms:F1} / {stats.P95Ms:F1} / {stats.MaxMs:F1} ms");

    private static string Timing(TimingStats stats) => Invariant($"{stats.AverageMs:F1} / {stats.MaxMs:F1} ms");

    public static string Bitrate(double kbps) => kbps >= 1000
        ? Invariant($"{kbps / 1000:F1} Mbit/s")
        : Invariant($"{kbps:F0} kbit/s");

    private static string FormatMegabytes(long bytes) => Invariant($"{bytes / 1024.0 / 1024:F0} MB");

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
