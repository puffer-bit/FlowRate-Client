using Client.Application.Sessions.Hybrid;
using Client.Core.Media;
using Shared.Models.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class EncoderTroubleTests
{
    [Theory]
    // The encoder holds a picture longer than the interval and still takes every one
    [InlineData(60, 60, 0, 20, false)]
    [InlineData(142, 90, 0, 23, true)]
    // The rate was lowered on purpose
    [InlineData(142, 90, 52, 23, false)]
    [InlineData(142, 60, 40, 23, true)]
    // One picture on the edge of a window of half a second
    [InlineData(15, 13, 0, 5, false)]
    // More came in than was captured in the window
    [InlineData(60, 61, 0, 5, false)]
    public void EncoderIsSlowOnlyWhenItMissesPictures(double captured, double input, double limited, double p95,
        bool isSlow)
    {
        var encoder = new EncoderPerf("vah264enc", "GPU (VA-API)", captured, input, input,
            new LatencyStats(p95 / 2, p95, p95, 60), 8000, 8000, 0, 0, 16000) { LimitedPerSecond = limited };
        var stream = new StreamPerf(1, MediaSourceType.Screen, true, Encoder: encoder);

        Assert.Equal(isSlow, MediaPerfJournal.Troubles(stream).Any(trouble => trouble.Kind == "encoder-slow"));
    }

    [Fact]
    public void NothingIsMissedWithoutAMeasuredInput()
    {
        var encoder = new EncoderPerf("vah264enc", "CPU", 60, 0, 60, default, 8000, 8000, 0, 0, 16000);

        Assert.Equal(0, encoder.MissedShare);
    }
}
