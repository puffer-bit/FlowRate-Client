using Client.Analyzers.Streams;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Shared.Models.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class StreamPerfAnalysisTests
{
    private const int UserId = 7;
    private static readonly LatencyStats Latency = new(4, 8, 12, 60);

    private TimeSpan _now = TimeSpan.FromSeconds(100);

    [Fact]
    public void OneBadWindowIsNotAnIssue()
    {
        var analyzer = Create(isOwn: true);

        Read(analyzer, Own(input: 40));
        Assert.Empty(analyzer.Issues);

        Read(analyzer, Own(input: 60));
        Read(analyzer, Own(input: 40));
        Assert.Empty(analyzer.Issues);

        Read(analyzer, Own(input: 40));
        Assert.Equal(StreamIssueKind.EncoderBehind, Assert.Single(analyzer.Issues).Kind);
    }

    [Fact]
    public void IssueOfTheMediaOutlivesAShortGoodSpell()
    {
        var analyzer = Create(isOwn: true);
        Read(analyzer, Own(input: 40), 2);

        Read(analyzer, Own(), 2);
        Assert.Single(analyzer.Issues);

        Read(analyzer, Own(), 2);
        Assert.Empty(analyzer.Issues);
    }

    [Theory]
    [InlineData(60, 60, 50, 60, "none", 5, 0, null)]
    [InlineData(60, 52, 52, 60, "none", 5, 0, StreamIssueKind.EncoderBehind)]
    [InlineData(60, 60, 40, 60, "none", 5, 0, StreamIssueKind.EncoderBehind)]
    [InlineData(60, 60, 60, 60, "bandwidth", 5, 0, StreamIssueKind.BandwidthLimited)]
    [InlineData(60, 60, 60, 60, "none", 120, 0, StreamIssueKind.SendDelayed)]
    [InlineData(60, 60, 60, 60, "none", 5, 4, StreamIssueKind.PacketLoss)]
    [InlineData(60, 60, 60, 350, "none", 5, 0, StreamIssueKind.HighRoundTrip)]
    // A distant server, which is nothing to warn of
    [InlineData(60, 60, 60, 200, "none", 5, 0, null)]
    public void TroublesOfOurOwnStreamAreTold(double captured, double input, double output, double roundTrip,
        string limitation, double pacerMs, double loss, StreamIssueKind? expected)
    {
        var analyzer = Create(isOwn: true);
        Read(analyzer, Own(captured, input, output, limitation, pacerMs, loss), 2, roundTrip);

        Assert.Equal(expected, StreamIssue.Worst(analyzer.Issues)?.Kind);
    }

    [Fact]
    public void OurOwnStreamIsNotBlamedForReceivingNothing()
    {
        var analyzer = Create(isOwn: true);

        for (var i = 0; i < 5; i++)
            analyzer.Update(new TransportStatsSample(null, 0, 0, []), null, false, _now += TimeSpan.FromSeconds(2));

        Assert.Empty(analyzer.Issues);
    }

    [Fact]
    public void DecoderAndSoundOfAWatchedStreamAreTold()
    {
        var analyzer = Create();
        Read(analyzer, new StreamPerf(UserId, MediaSourceType.Screen, false,
            Decoder: new DecoderPerf("dav1ddec", false, 60, 40, Latency, 5, 6, 3),
            Audio: new AudioReceivePerf(96, 0, 2, 40, 40, 20, 0, 0, 0) { Packets = 50 }), 2);

        Assert.Equal([StreamIssueKind.AudioConcealed, StreamIssueKind.DecoderBehind],
            analyzer.Issues.Select(issue => issue.Kind));
        Assert.All(analyzer.Issues, issue => Assert.Equal(StreamIssueSeverity.Critical, issue.Severity));
    }

    [Fact]
    public void IssueOfTheMediaGoesOnceTheMediaIsNotMeasured()
    {
        var analyzer = Create(isOwn: true);
        Read(analyzer, Own(input: 40), 2);

        analyzer.Update(new TransportStatsSample(null, 0, 0, []), null, false, _now += TimeSpan.FromSeconds(2));
        Assert.Single(analyzer.Issues);

        analyzer.Update(new TransportStatsSample(null, 0, 0, []), null, false, _now += TimeSpan.FromSeconds(10));
        Assert.Empty(analyzer.Issues);
    }

    [Fact]
    public void IssueTellsHowLongItLasts()
    {
        var analyzer = Create(isOwn: true);
        Read(analyzer, Own(input: 40), 6);

        Assert.Equal(TimeSpan.FromSeconds(5), Assert.Single(analyzer.Issues).Duration);
    }

    [Fact]
    public void DelayIsMadeUpOfTheStagesOfThisDevice()
    {
        var watched = new StreamPerf(UserId, MediaSourceType.Screen, false,
            Decoder: new DecoderPerf("dav1ddec", false, 60, 60, Latency, 0, 1, 0) { QueueMs = new LatencyStats(1, 2, 3, 60) });
        var delay = StreamDelay.Of(watched, new FrameStats(60, 60, 0, 60, 60, WaitMs: 33));

        Assert.Equal(38, delay!.TotalMs);
        Assert.Equal([StreamDelayStage.DecoderQueue, StreamDelayStage.Decode, StreamDelayStage.Present],
            delay.Stages.Select(stage => stage.Stage));

        // The preview of our own stream adds nothing to what is sent
        Assert.Equal(9, StreamDelay.Of(Own(), new FrameStats(60, 60, 0, 60, 60, WaitMs: 33))!.TotalMs);
        Assert.Null(StreamDelay.Of(null, null));
    }

    [Fact]
    public void CoderIsToldByItsUsualName()
    {
        Assert.Equal(new StreamCoder(true, "NVIDIA NVENC", true), StreamCoder.Of(Own()));
        Assert.Equal(new StreamCoder(false, "dav1d", false), StreamCoder.Of(new StreamPerf(UserId, MediaSourceType.Screen,
            false, Decoder: new DecoderPerf("dav1ddec", false, 60, 60, Latency, 0, 0, 0))));
        Assert.Null(StreamCoder.Of(null));
    }

    [Theory]
    [InlineData("c2.qti.avc.decoder", true)]
    [InlineData("c2.android.avc.decoder", false)]
    [InlineData("libvpx", false)]
    [InlineData("something", null)]
    public void DecoderOfLibWebRTCIsToldAsFarAsItsNameAllows(string implementation, bool? isHardware)
    {
        var receive = new VideoReceivePerf(0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, implementation);

        Assert.Equal(new StreamCoder(false, implementation, isHardware),
            StreamCoder.Of(new StreamPerf(UserId, MediaSourceType.Screen, false, receive)));
    }

    [Fact]
    public void StreamWithoutMediaHasNoData()
    {
        VideoReceivePerf Receive(long packets) => new(0, packets, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        StreamPerf Watched(long packets) => new(UserId, MediaSourceType.Screen, false, Receive(packets));

        Assert.False(StreamActivity.HasData(null));
        Assert.False(StreamActivity.HasData(new StreamPerf(UserId, MediaSourceType.Screen, false)));
        Assert.False(StreamActivity.HasData(Watched(0)));
        Assert.True(StreamActivity.HasData(Watched(5)));

        // Our own still screen gives the encoder nothing, and still fares well
        Assert.True(StreamActivity.HasData(Own(captured: 0, input: 0)));
    }

    private static StreamHealthAnalyzer Create(bool isOwn = false) =>
        new(UserId, TimeSpan.FromSeconds(100), isOwn: isOwn);

    private void Read(StreamHealthAnalyzer analyzer, StreamPerf stream, int times = 1, double roundTripMs = 20)
    {
        for (var i = 0; i < times; i++)
            analyzer.UpdatePerf(stream, new NetworkPerf(roundTripMs, null, null, null, false), _now += TimeSpan.FromSeconds(1));
    }

    private static StreamPerf Own(double captured = 60, double input = 60, double? output = null,
        string limitation = "none", double pacerMs = 5, double loss = 0) =>
        new(UserId, MediaSourceType.Screen, true,
            Send: new VideoSendPerf(8000, 9000, 60, pacerMs, 0, 0, 0, 0, 0, limitation, loss, 20),
            Encoder: new EncoderPerf("nvh264enc", "GPU", captured, input, output ?? input, Latency, 8000, 9000, 0, 0, 0));
}
