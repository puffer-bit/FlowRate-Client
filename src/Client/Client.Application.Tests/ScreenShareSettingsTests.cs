using Client.Core.Media;
using Xunit;

namespace Client.Application.Tests;

public class ScreenShareSettingsTests
{
    [Theory]
    [InlineData(1080, 60, 5700)]
    [InlineData(1080, 144, 13600)]
    [InlineData(1440, 60, 10100)]
    [InlineData(2160, 60, 22600)]
    [InlineData(2160, 144, 54300)]
    public void RecommendedBitrateFollowsTheSquareOfTheHeight(int height, int framerate, int expected) =>
        Assert.Equal(expected, new ScreenShareSettings { MaxHeight = height, Framerate = framerate }.RecommendedBitrateKbps);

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
        Assert.True(known.IsHighResolution);
        Assert.True(unknown.IsHighResolution);
        Assert.False((known with { SourceHeight = 1440 }).IsHighResolution);
    }

    [Theory]
    [InlineData(1440, 1440)]
    [InlineData(2160, 2160)]
    [InlineData(ScreenShareSettings.NativeHeight, ScreenShareSettings.NativeHeight)]
    [InlineData(1200, ScreenShareSettings.DefaultMaxHeight)]
    public void NormalizeKeepsTheOfferedHeights(int height, int expected) =>
        Assert.Equal(expected, new ScreenShareSettings { MaxHeight = height }.Normalize().MaxHeight);
}
