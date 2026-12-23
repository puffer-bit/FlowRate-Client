using Client.Core.Media;
using Client.Core.Settings;
using Xunit;

namespace Client.Application.Tests;

public sealed class AudioCapabilitiesTests
{
    // The browser: its own suppressor, on or off
    private static readonly AudioCapabilities Browser =
        new([NoiseSuppressionLevel.Off, NoiseSuppressionLevel.Moderate], false, false);

    [Theory]
    [InlineData(NoiseSuppressionLevel.Off, NoiseSuppressionLevel.Off)]
    [InlineData(NoiseSuppressionLevel.Low, NoiseSuppressionLevel.Moderate)]
    [InlineData(NoiseSuppressionLevel.Moderate, NoiseSuppressionLevel.Moderate)]
    [InlineData(NoiseSuppressionLevel.VeryHigh, NoiseSuppressionLevel.Moderate)]
    [InlineData(NoiseSuppressionLevel.Neural, NoiseSuppressionLevel.Moderate)]
    [InlineData(NoiseSuppressionLevel.NeuralAndWebRtc, NoiseSuppressionLevel.Moderate)]
    public void ASavedLevelTheBrowserLacksRunsAsItsSuppressor(NoiseSuppressionLevel saved, NoiseSuppressionLevel expected) =>
        Assert.Equal(expected, Browser.Resolve(saved));

    [Fact]
    public void EveryLevelRunsWhereAllAre()
    {
        foreach (var level in Enum.GetValues<NoiseSuppressionLevel>())
            Assert.Equal(level, AudioCapabilities.Full.Resolve(level));
    }

    [Fact]
    public void APlatformWithoutSuppressionRunsNone() =>
        Assert.Equal(NoiseSuppressionLevel.Off,
            new AudioCapabilities([NoiseSuppressionLevel.Off], false, false).Resolve(NoiseSuppressionLevel.High));
}
