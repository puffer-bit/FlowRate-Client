using Client.Avalonia.Localization;
using Client.ViewModels.Sessions.Hybrid;
using Xunit;

namespace Client.Application.Tests;

public sealed class CallStatusTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NothingIsShownWithoutATransport() =>
        Assert.Null(CallStatusText.Format(false, true, Now.AddMinutes(-1), Now));

    [Fact]
    public void NothingIsShownOutsideACall() =>
        Assert.Null(CallStatusText.Format(true, false, null, Now));

    [Fact]
    public void ACallNobodyJoinedYetIsWaiting() =>
        Assert.Equal(Strings.Get("calls.waiting"), CallStatusText.Format(true, true, null, Now));

    [Fact]
    public void AShortCallShowsMinutesAndSeconds() =>
        Assert.Equal("02:05", CallStatusText.Format(true, true, Now.AddSeconds(-125), Now));

    [Fact]
    public void ALongCallShowsHoursToo() =>
        Assert.Equal("1:00:07", CallStatusText.Format(true, true, Now.AddSeconds(-3607), Now));

    // The server's clock may be a little ahead of ours
    [Fact]
    public void AStartInTheFutureCountsFromZero() =>
        Assert.Equal("00:00", CallStatusText.Format(true, true, Now.AddSeconds(3), Now));
}
