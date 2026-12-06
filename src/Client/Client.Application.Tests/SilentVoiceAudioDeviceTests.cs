using Client.Application.Ports;
using Client.Core.Settings;
using Xunit;

namespace Client.Application.Tests;

public sealed class SilentVoiceAudioDeviceTests
{
    [Fact]
    public void TheVoicesArePulledEvery10Milliseconds_UntilThePlaybackStops()
    {
        using var device = new SilentVoiceAudioDevice();
        var pulled = 0;
        var length = 0;

        Assert.True(device.StartPlayback(samples =>
        {
            length = samples.Length;
            Interlocked.Increment(ref pulled);
        }));

        Thread.Sleep(300);
        device.StopPlayback();
        var count = Volatile.Read(ref pulled);

        // Held to the clock: about 30, with room for a slow machine
        Assert.InRange(count, 10, 40);
        Assert.Equal(960, length);

        Thread.Sleep(50);
        Assert.Equal(count, Volatile.Read(ref pulled));
    }

    [Fact]
    public void OnlyAPcmInputIsAMicrophone()
    {
        using var device = new SilentVoiceAudioDevice();

        using var pcm = device.CreateMicrophone(new PcmAudioInput(), 1, NoiseSuppressionLevel.Off, null, false, false);
        Assert.IsType<PcmMicrophone>(pcm);
        Assert.Null(device.CreateMicrophone(new DeviceAudioInput(null), 1, NoiseSuppressionLevel.Off, null, false, false));
    }
}
