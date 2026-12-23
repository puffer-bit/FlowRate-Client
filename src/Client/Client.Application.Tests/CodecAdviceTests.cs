using Client.Core.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class CodecAdviceTests
{
    private static readonly CodecCandidate H264 = new(VideoCodec.H264, "vah264enc");
    private static readonly CodecCandidate SoftwareH264 = new(VideoCodec.H264, "openh264enc");
    private static readonly CodecCandidate Av1 = new(VideoCodec.AV1, "vaav1enc");

    private static VideoCodec? Advise(int framerate, CodecCandidate[] candidates, params EncoderRun[] runs) =>
        CodecAdvice.ForScreen(candidates, 1440, framerate, runs);

    [Fact]
    public void GoesByTheRateAndTheHardware()
    {
        Assert.Null(Advise(60, []));
        Assert.Equal(VideoCodec.H264, Advise(60, [H264, Av1]));
        Assert.Equal(VideoCodec.AV1, Advise(120, [H264, Av1]));
        Assert.Equal(VideoCodec.H264, Advise(120, [H264]));
        Assert.Equal(VideoCodec.AV1, Advise(30, [SoftwareH264, Av1]));
    }

    [Fact]
    public void ACameraGoesByTheServerWhileItsCodecCanBeSent()
    {
        Assert.Equal(VideoCodec.AV1, CodecAdvice.ForCamera([H264, Av1], VideoCodec.AV1));
        Assert.Equal(VideoCodec.H264, CodecAdvice.ForCamera([H264, Av1], VideoCodec.VP8));
        Assert.Null(CodecAdvice.ForCamera([], VideoCodec.VP8));
    }

    [Fact]
    public void AnEncoderThatFellBehindGivesWayUnlessTheOtherIsWorse()
    {
        var slow = new EncoderRun("vaav1enc", 1440, 120, 0.2);

        Assert.Equal(VideoCodec.H264, Advise(120, [H264, Av1], slow));
        Assert.Equal(VideoCodec.AV1, Advise(120, [H264, Av1], slow, new EncoderRun("vah264enc", 1440, 120, 0.4)));
        Assert.Equal(VideoCodec.AV1, Advise(120, [SoftwareH264, Av1], slow));
    }

    [Fact]
    public void ARunTellsOfHeavierSharesWhenItFailedAndOfLighterWhenItKeptUp()
    {
        EncoderRun[] runs = [new("a", 1080, 120, 0.3), new("b", 1440, 120, 0)];

        Assert.False(EncoderRun.Find(runs, "a", 1440, 120)!.KeptUp);
        Assert.Null(EncoderRun.Find(runs, "a", 1080, 60));
        Assert.True(EncoderRun.Find(runs, "b", 1080, 60)!.KeptUp);
        Assert.Null(EncoderRun.Find(runs, "b", 2160, 120));
    }

    [Fact]
    public void TheMeterCountsOnlyTheFullRateAfterTheStart()
    {
        var meter = new EncoderRunMeter(1440, 120);
        var second = TimeSpan.FromSeconds(1);

        void Feed(int seconds, double captured, double input)
        {
            for (var i = 0; i < seconds; i++)
                meter.Add(new EncoderPerf("vaav1enc", "", captured, input, input, default, 0, 0, 0, 0, 0), second);
        }

        // The start, then a still screen
        Feed(5, 120, 10);
        Feed(60, 20, 10);
        Assert.Null(meter.Run);

        Feed(29, 120, 90);
        Assert.Null(meter.Run);
        Feed(1, 120, 90);
        Assert.Equal(0.25, meter.Run!.MissedShare, 3);
        Assert.Equal(("vaav1enc", 1440, 120), (meter.Run.Encoder, meter.Run.Height, meter.Run.Framerate));
    }
}
