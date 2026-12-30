using System;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Client.Avalonia.Video.Preview;

/// <summary>Made-up statistics of a watched screen, so every part of the overlay can be seen without a session.</summary>
internal static class SamplePerf
{
    public static NetworkPerf Network() => new(18 + Random.Shared.Next(10), 6200, 90, 4100, false, "host", "host");

    public static StreamPerf Stream(ScreenStreamVM stream)
    {
        var wobble = Random.Shared.NextDouble();
        var decode = new LatencyStats(1.2 + wobble, 2.5 + wobble * 3, 6 + wobble * 10, 30);

        return new StreamPerf(stream.UserId, stream.SourceType, stream.IsSelf,
            new VideoReceivePerf(4000 + wobble * 300, 380, wobble * 3, 2, 20 + wobble * 30, 30, 0.4, 3, 30, 30, 0,
                wobble > 0.9 ? 1 : 0, wobble > 0.9 ? 300 : 0, 2, 0, 0, 0, 0, 0,
                WaitMs: new TimingStats(2 + wobble * 5, 12, 30), HandoffMs: new TimingStats(0.1, 0.4, 30)),
            new DecoderPerf(Decoder(stream.Codec), stream.Codec != WebRTCVideoCodecs.AV1, 30, 30, decode, 0, wobble > 0.7 ? 3 : 1, 0),
            Audio: stream.IsCamera ? null : new AudioReceivePerf(96, wobble, 2, 45, 40, wobble * 2, 0.2, 0.1, 0));
    }

    private static string Decoder(WebRTCVideoCodecs codec) => codec switch
    {
        WebRTCVideoCodecs.AV1 => "dav1ddec",
        WebRTCVideoCodecs.VP9 => "vavp9dec",
        _ => "vah264dec"
    };
}
