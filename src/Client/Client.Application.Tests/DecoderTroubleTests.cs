using Client.Application.Sessions.Hybrid;
using Client.Core.Media;
using Shared.Models.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class DecoderTroubleTests
{
    [Theory]
    // The delay is longer than the interval between two pictures, and every one comes out
    [InlineData(120, 120, 0, 0, 1, 0, false)]
    // A bunch the network held back, worked off at once
    [InlineData(120, 120, 0, 0, 52, 0, false)]
    // The window ended in the middle of a bunch
    [InlineData(120, 80, 0, 0, 40, 0, false)]
    // Too few come out in two windows
    [InlineData(120, 80, 0.3, 0, 0, 0, true)]
    // The queue never runs empty
    [InlineData(120, 115, 0, 5, 12, 0, true)]
    [InlineData(120, 120, 0, 0, 60, 30, true)]
    // One picture on the edge of a window of a still screen
    [InlineData(4, 2, 0.5, 0, 0, 0, false)]
    public void DecoderIsBehindOnlyWhenItDoesNotKeepUp(double input, double output, double missedBefore, int minQueued,
        int maxQueued, long dropped, bool isBehind)
    {
        var decoder = new DecoderPerf("vah264dec", true, input, output, new LatencyStats(8, 21.5, 30, 120), 0,
            maxQueued, dropped) { MinQueued = minQueued, PreviousMissedShare = missedBefore };
        var stream = new StreamPerf(1, MediaSourceType.Screen, false, Decoder: decoder);

        Assert.Equal(isBehind, MediaPerfJournal.Troubles(stream).Any());
    }
}
