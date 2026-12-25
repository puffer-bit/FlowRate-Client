using Client.Core.Sessions.Hybrid;
using Xunit;

namespace Client.Application.Tests;

public sealed class TransportStatsSampleTests
{
    [Fact]
    public void LossEverySenderSharesIsOurs()
    {
        var sample = Sample(Stream(1, 95, 5), Stream(2, 90, 10));

        Assert.Equal(5, sample.OwnInboundLossPercent!.Value, 3);
        Assert.Equal(0, sample.SenderLossPercent(1)!.Value, 3);
        Assert.Equal(5, sample.SenderLossPercent(2)!.Value, 3);
    }

    [Fact]
    public void ASingleSenderCannotBeToldApartFromUs()
    {
        var sample = Sample(Stream(1, 90, 10));

        Assert.Equal(10, sample.OwnInboundLossPercent!.Value, 3);
        Assert.Equal(10, sample.SenderLossPercent(1)!.Value, 3);
    }

    [Fact]
    public void TheStreamsOfAUserCountByTheirPackets()
    {
        // 10 of 100 video packets and none of 100 voice packets lost
        var sample = Sample(Stream(1, 90, 10), Stream(1, 100, 0));

        Assert.Equal(100.0 * 10 / 200, sample.LossByUser()[1].LossPercent, 3);
    }

    [Fact]
    public void ASenderOfAFewPacketsDoesNotDecideOurLoss()
    {
        var sample = Sample(Stream(1, 90, 10), Stream(2, 5, 0));

        Assert.Equal(10, sample.OwnInboundLossPercent!.Value, 3);
        Assert.Equal(ConnectionQuality.Poor, sample.Quality);
    }

    [Fact]
    public void AUserWithoutStreamsHasNoLoss() => Assert.Null(Sample(Stream(1, 90, 10)).SenderLossPercent(2));

    [Fact]
    public void BatchLossLeavesOutLowPacketSenders()
    {
        var losses = Sample(Stream(1, 90, 10), Stream(2, 5, 0)).SenderLossByUser();

        Assert.Equal(10, losses[1], 3);
        Assert.False(losses.ContainsKey(2));
    }

    [Fact]
    public void BatchLossSubtractsSharedLossAfterCombiningEachUsersStreams()
    {
        var losses = Sample(Stream(1, 90, 10), Stream(1, 100, 0),
            Stream(2, 90, 10), Stream(3, 5, 0)).SenderLossByUser();

        Assert.Equal(0, losses[1], 3);
        Assert.Equal(5, losses[2], 3);
        Assert.False(losses.ContainsKey(3));
    }

    [Fact]
    public void EmptyReadingHasNoSenderLoss() => Assert.Empty(new TransportStatsSample(null, 0, 0).SenderLossByUser());

    [Fact]
    public void NothingMeasuredIsUnknownRatherThanGood() =>
        Assert.Equal(ConnectionQuality.Unknown, new TransportStatsSample(null, 0, null).Quality);

    [Theory]
    [InlineData(20, ConnectionQuality.Good)]
    [InlineData(200, ConnectionQuality.Fair)]
    [InlineData(400, ConnectionQuality.Poor)]
    public void RoundTripAloneIsRated(double roundTripMs, ConnectionQuality expected) =>
        Assert.Equal(expected, new TransportStatsSample(roundTripMs, 0, null).Quality);

    [Fact]
    public void ALostPacketOfASilentVoiceIsNotALoss()
    {
        // 6 s of a voice with DTX
        var sample = new TransportStatsSample(20, 0, null, Window: [new InboundPackets(1, 14, 1)]);

        Assert.Null(sample.OwnInboundLossPercent);
        Assert.Null(sample.SenderLossPercent(1));
        Assert.Equal(ConnectionQuality.Good, sample.Quality);
    }

    [Fact]
    public void RatingChangesAfterReadingsInARow()
    {
        var filter = new ConnectionQualityFilter();

        Assert.Equal(ConnectionQuality.Good, filter.Update(ConnectionQuality.Good));
        Assert.Equal(ConnectionQuality.Good, filter.Update(ConnectionQuality.Poor));
        Assert.Equal(ConnectionQuality.Good, filter.Update(ConnectionQuality.Good));
        Assert.Equal(ConnectionQuality.Good, filter.Update(ConnectionQuality.Poor));
        Assert.Equal(ConnectionQuality.Poor, filter.Update(ConnectionQuality.Poor));
        Assert.Equal(ConnectionQuality.Unknown, filter.Update(ConnectionQuality.Unknown));
    }

    private static TransportStatsSample Sample(params InboundPackets[] streams) => new(20, 0, 0, Window: streams);

    private static InboundPackets Stream(int userId, long received, long lost) => new(userId, received, lost);
}
