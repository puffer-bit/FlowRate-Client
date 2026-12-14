using System.Globalization;
using Client.Analyzers.Streams;
using Client.Avalonia.Localization;

namespace Client.Avalonia.Controls.Media;

/// <summary>The words of what is wrong with a stream, the same on the badges and in the statistics.</summary>
internal static class StreamIssueTexts
{
    private static readonly bool IsMobile = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    public static string Area(StreamIssueArea area) => Strings.Get("hybrid.screen.issues." + area switch
    {
        StreamIssueArea.Network => "network",
        StreamIssueArea.Source => "source",
        StreamIssueArea.Audio => "audio",
        StreamIssueArea.Encoder => "encoder",
        StreamIssueArea.Decoder => "decoder",
        _ => "render"
    });

    /// <summary>A couple of words, for a badge.</summary>
    public static string Short(StreamIssue issue)
    {
        var value = Figure(issue.Value);

        return issue.Kind switch
        {
            StreamIssueKind.PacketLoss => Strings.Format("hybrid.screen.issues.short.packetLoss", ("percent", value)),
            StreamIssueKind.HighJitter => Strings.Format("hybrid.screen.issues.short.highJitter", ("ms", value)),
            StreamIssueKind.BurstyArrival => Strings.Get("hybrid.screen.issues.short.burstyArrival"),
            StreamIssueKind.WaitingForKeyframe => Strings.Get("hybrid.screen.issues.short.waitingForKeyframe"),
            StreamIssueKind.HighRoundTrip => Strings.Format("hybrid.screen.issues.short.highRoundTrip", ("ms", value)),
            StreamIssueKind.BandwidthLimited => Strings.Get("hybrid.screen.issues.short.bandwidthLimited"),
            StreamIssueKind.SendDelayed => Strings.Get("hybrid.screen.issues.short.sendDelayed"),
            StreamIssueKind.NoSourceFrames => Strings.Get("hybrid.screen.issues.short.noSourceFrames"),
            StreamIssueKind.NoAudio => Strings.Get("hybrid.screen.issues.short.noAudio"),
            StreamIssueKind.AudioConcealed => Strings.Get("hybrid.screen.issues.short.audioConcealed"),
            StreamIssueKind.EncoderBehind => Strings.Get("hybrid.screen.issues.short.encoderBehind"),
            StreamIssueKind.DecoderBehind => Strings.Get("hybrid.screen.issues.short.decoderBehind"),
            StreamIssueKind.DecoderStalled => Strings.Get("hybrid.screen.issues.short.decoderStalled"),
            _ => Strings.Get("hybrid.screen.issues.short.rendererBehind")
        };
    }

    /// <summary>A sentence with the figures.</summary>
    public static string Describe(StreamIssue issue)
    {
        var value = Figure(issue.Value);
        var total = Figure(issue.Total);

        return issue.Kind switch
        {
            StreamIssueKind.PacketLoss => Strings.Format("hybrid.screen.issues.packetLoss", ("percent", value)),
            StreamIssueKind.HighJitter => Strings.Format("hybrid.screen.issues.highJitter", ("ms", value)),
            StreamIssueKind.BurstyArrival => Strings.Format("hybrid.screen.issues.burstyArrival", ("ms", value)),
            StreamIssueKind.WaitingForKeyframe =>
                Strings.Format("hybrid.screen.issues.waitingForKeyframe", ("seconds", value)),
            StreamIssueKind.HighRoundTrip => Strings.Format("hybrid.screen.issues.highRoundTrip", ("ms", value)),
            StreamIssueKind.BandwidthLimited =>
                Strings.Format("hybrid.screen.issues.bandwidthLimited", ("bitrate", StreamPerfLines.Bitrate(issue.Value))),
            StreamIssueKind.SendDelayed => Strings.Format("hybrid.screen.issues.sendDelayed", ("ms", value)),
            StreamIssueKind.NoSourceFrames => Strings.Format("hybrid.screen.issues.noSourceFrames", ("seconds", value)),
            StreamIssueKind.NoAudio => Strings.Format("hybrid.screen.issues.noAudio", ("seconds", value)),
            StreamIssueKind.AudioConcealed => Strings.Format("hybrid.screen.issues.audioConcealed", ("percent", value)),
            StreamIssueKind.EncoderBehind => Strings.Format("hybrid.screen.issues.encoderBehind", ("percent", value)),
            StreamIssueKind.DecoderBehind =>
                Strings.Format("hybrid.screen.issues.decoderBehind", ("shown", value), ("received", total)),
            StreamIssueKind.DecoderStalled => Strings.Format("hybrid.screen.issues.decoderStalled", ("seconds", value)),
            _ => Strings.Format("hybrid.screen.issues.rendererBehind", ("dropped", value), ("received", total))
        };
    }

    /// <summary>What the user can do about it. The client changes nothing by itself.</summary>
    public static string Advice(StreamIssueKind kind) => kind switch
    {
        StreamIssueKind.PacketLoss => Strings.Get("hybrid.screen.issues.advice.packetLoss"),
        StreamIssueKind.HighJitter or StreamIssueKind.BurstyArrival =>
            Strings.Get("hybrid.screen.issues.advice.highJitter"),
        StreamIssueKind.WaitingForKeyframe => Strings.Get("hybrid.screen.issues.advice.waitingForKeyframe"),
        StreamIssueKind.HighRoundTrip => Strings.Get("hybrid.screen.issues.advice.highRoundTrip"),
        StreamIssueKind.BandwidthLimited or StreamIssueKind.SendDelayed =>
            Strings.Get("hybrid.screen.issues.advice.bandwidthLimited"),
        StreamIssueKind.NoSourceFrames => Strings.Get("hybrid.screen.issues.advice.noSourceFrames"),
        StreamIssueKind.NoAudio => Strings.Get("hybrid.screen.issues.advice.noAudio"),
        StreamIssueKind.AudioConcealed => Strings.Get("hybrid.screen.issues.advice.packetLoss"),
        StreamIssueKind.EncoderBehind => Strings.Get("hybrid.screen.issues.advice.encoderBehind"),
        // A phone has no choice of a decoder
        StreamIssueKind.DecoderBehind => IsMobile
            ? Strings.Get("hybrid.screen.issues.advice.decoderBehindMobile")
            : Strings.Get("hybrid.screen.issues.advice.decoderBehind"),
        StreamIssueKind.DecoderStalled => IsMobile
            ? Strings.Get("hybrid.screen.issues.advice.decoderStalledMobile")
            : Strings.Get("hybrid.screen.issues.advice.decoderStalled"),
        _ => Strings.Get("hybrid.screen.issues.advice.rendererBehind")
    };

    /// <summary>How long an issue has lasted; null while it is too short to tell.</summary>
    public static string? Lasts(StreamIssue issue)
    {
        if (issue.Duration < TimeSpan.FromSeconds(1))
            return null;

        var time = issue.Duration < TimeSpan.FromMinutes(1)
            ? Strings.Format("hybrid.screen.issues.seconds", ("value", Figure(Math.Floor(issue.Duration.TotalSeconds))))
            : Strings.Format("hybrid.screen.issues.minutes", ("value", Figure(Math.Floor(issue.Duration.TotalMinutes))));

        return Strings.Format("hybrid.screen.issues.lasts", ("time", time));
    }

    // Whole numbers read best; a small share of a percent keeps one decimal
    private static string Figure(double value) =>
        value.ToString(value < 10 && value % 1 != 0 ? "0.#" : "0", CultureInfo.InvariantCulture);
}
