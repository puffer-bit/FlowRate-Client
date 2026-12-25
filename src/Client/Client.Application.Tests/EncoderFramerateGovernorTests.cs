using Client.Core.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class EncoderFramerateGovernorTests
{
    // Feeds frames of a fixed size at the current limit for the given time, as an encoder with a floor does
    private static TimeSpan Feed(EncoderFramerateGovernor governor, TimeSpan start, TimeSpan duration, int bytes,
        int targetKbps, Func<int>? bytesOf = null)
    {
        var now = start;

        while (now < start + duration)
        {
            governor.OnFrame(now, bytesOf?.Invoke() ?? bytes, false, targetKbps);
            now += TimeSpan.FromSeconds(1 / governor.Limit);
        }

        return now;
    }

    [Fact]
    public void Keeps_the_rate_while_the_encoder_meets_its_target()
    {
        var governor = new EncoderFramerateGovernor(30);

        // 6000 kbit/s at 30 fps is 25 KB a frame
        Feed(governor, TimeSpan.Zero, TimeSpan.FromSeconds(10), 25_000, 6000);

        Assert.False(governor.IsLimited);
        Assert.Equal(30, governor.Limit);
    }

    [Fact]
    public void Lowers_the_rate_to_fit_frames_that_cannot_get_smaller()
    {
        var governor = new EncoderFramerateGovernor(30);

        // A floor of 4 KB a frame against 300 kbit/s: about 9 frames a second fit
        Feed(governor, TimeSpan.Zero, TimeSpan.FromSeconds(6), 4000, 300);

        Assert.True(governor.IsLimited);
        Assert.InRange(governor.Limit, 7, 9.5);
    }

    [Fact]
    public void Does_not_lower_the_rate_for_a_single_window_of_overshoot()
    {
        var governor = new EncoderFramerateGovernor(30);
        var now = Feed(governor, TimeSpan.Zero, TimeSpan.FromSeconds(3), 25_000, 6000);

        // One second of twice the target, as an encoder settling after a change of bitrate
        now = Feed(governor, now, TimeSpan.FromSeconds(1.05), 50_000, 6000);
        Feed(governor, now, TimeSpan.FromSeconds(3), 25_000, 6000);

        Assert.False(governor.IsLimited);
    }

    [Fact]
    public void Never_goes_below_the_least_rate()
    {
        var governor = new EncoderFramerateGovernor(30);

        Feed(governor, TimeSpan.Zero, TimeSpan.FromSeconds(10), 4000, 30);

        Assert.Equal(EncoderFramerateGovernor.MinFramerate, governor.Limit);
    }

    [Fact]
    public void Leaves_keyframes_out()
    {
        var governor = new EncoderFramerateGovernor(30);
        var now = TimeSpan.Zero;

        for (var i = 0; i < 300; i++, now += TimeSpan.FromSeconds(1 / 30.0))
            governor.OnFrame(now, i % 15 == 0 ? 100_000 : 25_000, i % 15 == 0, 6000);

        Assert.False(governor.IsLimited);
    }

    [Fact]
    public void Comes_back_fast_once_the_estimate_recovers()
    {
        var governor = new EncoderFramerateGovernor(30);
        var now = Feed(governor, TimeSpan.Zero, TimeSpan.FromSeconds(6), 4000, 300);
        Assert.True(governor.IsLimited);

        // The floor stays at 4 KB, and 1500 kbit/s carries 45 of them a second
        Feed(governor, now, TimeSpan.FromSeconds(5), 4000, 1500);

        Assert.False(governor.IsLimited);
        Assert.Equal(30, governor.Limit);
    }

    [Fact]
    public void Probes_up_by_a_step_an_encoder_that_fills_its_frames_to_the_target()
    {
        var governor = new EncoderFramerateGovernor(30);
        var now = Feed(governor, TimeSpan.Zero, TimeSpan.FromSeconds(6), 4000, 300);
        var limited = governor.Limit;

        // Frames as large as the target allows at the current rate: their size tells nothing, so the
        // rate is tried a step higher after the probe interval, once in these 11 seconds
        Feed(governor, now, TimeSpan.FromSeconds(11), 0, 300, () => (int)(300 * 1000 / 8 / governor.Limit * 0.95));

        Assert.InRange(governor.Limit, limited * 1.2, limited * 1.3);
    }
}
