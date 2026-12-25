using Client.Core.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class ScreenShareSettingsTests
{
    [Theory]
    [InlineData(null, 1080, 30, 4000)]
    [InlineData(VideoCodec.H264, 720, 30, 2200)]
    [InlineData(VideoCodec.H264, 1080, 60, 5700)]
    [InlineData(VideoCodec.H264, 1440, 120, 12300)]
    [InlineData(VideoCodec.H264, 2160, 120, 22600)]
    [InlineData(VideoCodec.VP8, 1080, 60, 5700)]
    [InlineData(VideoCodec.AV1, 720, 30, 1100)]
    [InlineData(VideoCodec.AV1, 1080, 60, 2800)]
    [InlineData(VideoCodec.AV1, 1440, 120, 6200)]
    [InlineData(VideoCodec.AV1, 2160, 120, 11300)]
    public void RecommendedBitrateFollowsTheCodecTheHeightAndTheRate(VideoCodec? codec, int height, int framerate,
        int expected) =>
        Assert.Equal(expected, new ScreenShareSettings { Codec = codec, MaxHeight = height, Framerate = framerate }
            .RecommendedBitrateKbps);

    [Fact]
    public void SavedFormerHighFramerateBecomesTheHighestRate() =>
        Assert.Equal(120, new ScreenShareSettings { Framerate = 144 }.Normalize().Framerate);

    [Fact]
    public void NativeTakesItsBitrateFromTheSourceAndScalesNothingDown()
    {
        var known = new ScreenShareSettings { MaxHeight = ScreenShareSettings.NativeHeight, Framerate = 60, SourceHeight = 2160 };
        var unknown = known with { SourceHeight = null };

        Assert.Equal(2160, known.ExpectedHeight);
        Assert.Equal(new ScreenShareSettings { MaxHeight = 2160, Framerate = 60 }.RecommendedBitrateKbps,
            known.RecommendedBitrateKbps);
        Assert.Equal(1440, unknown.ExpectedHeight);
        Assert.True(known.ScaleHeight >= 2160);
    }

    [Theory]
    [InlineData(1440, 1440)]
    [InlineData(2160, 2160)]
    [InlineData(ScreenShareSettings.NativeHeight, ScreenShareSettings.NativeHeight)]
    [InlineData(1200, ScreenShareSettings.DefaultMaxHeight)]
    public void NormalizeKeepsTheOfferedHeights(int height, int expected) =>
        Assert.Equal(expected, new ScreenShareSettings { MaxHeight = height }.Normalize().MaxHeight);
}
