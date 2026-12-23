using Client.Application.Ports;
using Xunit;

namespace Client.Application.Tests;

public sealed class RawVideoInputTests
{
    [Fact]
    public void SizeOfAPicture_FollowsTheFormat()
    {
        Assert.Equal(4 * 6 * 4, new RawVideoInput(4, 6).FrameSize);
        Assert.Equal(4 * 6 * 3 / 2, new RawVideoInput(4, 6, format: RawVideoFormat.I420).FrameSize);
        Assert.Throws<ArgumentException>(() => new RawVideoInput(5, 6, format: RawVideoFormat.I420));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RawVideoInput(4, 6, framerate: 0));
    }

    [Fact]
    public void PictureOfAnotherSize_IsRefused() =>
        Assert.Throws<ArgumentException>(() => new RawVideoInput(2, 2).WriteFrame(new byte[15]));

    [Fact]
    public void Nothing_UntilWritten_ThenTheLastPictureAgain_AndTheNewestReplacesOneNotTaken()
    {
        var input = new RawVideoInput(2, 2);
        Assert.Null(input.TakeFrame());

        input.WriteFrame(Picture(1));
        Assert.Equal(1, input.TakeFrame()![0]);

        // A late host: the same picture goes out again
        Assert.Equal(1, input.TakeFrame()![0]);

        // An early host: the picture nobody took is replaced
        input.WriteFrame(Picture(2));
        input.WriteFrame(Picture(3));
        Assert.Equal(3, input.TakeFrame()![0]);

        input.Clear();
        Assert.Null(input.TakeFrame());
    }

    [Fact]
    public async Task WriteAsync_WaitsUntilThePictureBeforeWasTaken()
    {
        var input = new RawVideoInput(2, 2);
        await input.WriteFrameAsync(Picture(1), TestContext.Current.CancellationToken);

        var second = input.WriteFrameAsync(Picture(2), TestContext.Current.CancellationToken).AsTask();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);

        Assert.Equal(1, input.TakeFrame()![0]);
        await second.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(2, input.TakeFrame()![0]);
    }

    private static byte[] Picture(byte value) => Enumerable.Repeat(value, 16).ToArray();
}
