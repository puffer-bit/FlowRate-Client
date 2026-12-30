using System.Collections.Generic;
using Client.Analyzers.Streams;

namespace Client.Avalonia.Video.Preview;

/// <param name="Framerate">How fast the pattern is fed meanwhile; 0 freezes it.</param>
/// <param name="ClearsPicture">The surface is cleared, as when the decoder fails.</param>
internal sealed record IssueScenario(string Name, int Framerate, IReadOnlyList<StreamIssue> Issues, bool ClearsPicture = false);

/// <summary>
/// The states the test cycles through, with figures the analyzer might report. Every kind of issue is in one of them.
/// </summary>
internal static class IssueScenarios
{
    public const int NormalFramerate = 60;

    public static IReadOnlyList<IssueScenario> All { get; } =
    [
        new("No issues", NormalFramerate, []),
        new("Light packet loss", NormalFramerate,
        [
            new(StreamIssueKind.PacketLoss, StreamIssueSeverity.Warning, 4.2)
        ]),
        new("High jitter", NormalFramerate,
        [
            new(StreamIssueKind.HighJitter, StreamIssueSeverity.Warning, 65)
        ]),
        new("Heavy loss, frozen picture", 0,
        [
            new(StreamIssueKind.PacketLoss, StreamIssueSeverity.Critical, 18),
            new(StreamIssueKind.WaitingForKeyframe, StreamIssueSeverity.Critical, 4)
        ]),
        new("Frames come in bunches", 40,
        [
            new(StreamIssueKind.BurstyArrival, StreamIssueSeverity.Warning, 240)
        ]),
        new("Streamer sends nothing", 0,
        [
            new(StreamIssueKind.NoSourceFrames, StreamIssueSeverity.Critical, 6)
        ]),
        new("Sound is missing", NormalFramerate,
        [
            new(StreamIssueKind.NoAudio, StreamIssueSeverity.Warning, 4)
        ]),
        new("Rendering falls behind", 24,
        [
            new(StreamIssueKind.RendererBehind, StreamIssueSeverity.Warning, 36, 60)
        ]),
        new("Decoder stalled", 0,
        [
            new(StreamIssueKind.DecoderStalled, StreamIssueSeverity.Critical, 4)
        ], ClearsPicture: true),
        new("Decoder falls behind", 40,
        [
            new(StreamIssueKind.DecoderBehind, StreamIssueSeverity.Critical, 40, 60)
        ]),
        new("Sound breaks up", NormalFramerate,
        [
            new(StreamIssueKind.AudioConcealed, StreamIssueSeverity.Warning, 7.5)
        ]),
        new("Long way to the server", NormalFramerate,
        [
            new(StreamIssueKind.HighRoundTrip, StreamIssueSeverity.Warning, 320)
        ]),
        new("Our own share: packets wait to leave", NormalFramerate,
        [
            new(StreamIssueKind.SendDelayed, StreamIssueSeverity.Warning, 450)
        ]),
        new("Our own share: slow encoder, slow network", NormalFramerate,
        [
            new(StreamIssueKind.EncoderBehind, StreamIssueSeverity.Critical, 28),
            new(StreamIssueKind.BandwidthLimited, StreamIssueSeverity.Warning, 2400)
        ]),
        new("Everything at once", 20,
        [
            new(StreamIssueKind.PacketLoss, StreamIssueSeverity.Warning, 6.1),
            new(StreamIssueKind.HighJitter, StreamIssueSeverity.Warning, 40),
            new(StreamIssueKind.NoAudio, StreamIssueSeverity.Warning, 6),
            new(StreamIssueKind.RendererBehind, StreamIssueSeverity.Warning, 10, 30)
        ])
    ];
}
