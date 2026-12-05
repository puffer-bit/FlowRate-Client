using Client.Application.Ports;
using Xunit;

namespace Client.Application.Tests;

public class PcmAudioInputTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    [Fact]
    public void Read_GivesWhatWasWritten_ThenSilence()
    {
        var input = new PcmAudioInput();
        input.Write([1, 2, 3]);
        var frame = new short[5];

        Assert.True(input.Read(frame));
        Assert.Equal([1, 2, 3, 0, 0], frame);

        Assert.False(input.Read(frame));
        Assert.All(frame, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Stereo_IsMixedDownToTheMonoVoice()
    {
        var input = new PcmAudioInput(channels: 2);
        Assert.Equal(4, input.Write([100, 300, -50, -150]));
        var frame = new short[2];

        input.Read(frame);

        Assert.Equal([200, -100], frame);
    }

    [Fact]
    public void Stereo_TakesWholeFramesOnly() =>
        Assert.Throws<ArgumentException>(() => new PcmAudioInput(channels: 2).Write([1, 2, 3]));

    [Fact]
    public void Write_TakesWhatFits()
    {
        var input = new PcmAudioInput(bufferLength: TimeSpan.FromMilliseconds(20));
        var capacity = PcmAudioInput.SampleRate / 50;

        Assert.Equal(capacity, input.Write(new short[capacity + 100]));
        Assert.Equal(0, input.Write(new short[10]));
        Assert.Equal(TimeSpan.FromMilliseconds(20), input.Buffered);
    }

    [Fact]
    public async Task WriteAsync_WaitsForRoom_AndGoesOnOnceTheVoiceTakesSome()
    {
        var input = new PcmAudioInput(bufferLength: TimeSpan.FromMilliseconds(20));
        var capacity = PcmAudioInput.SampleRate / 50;
        var samples = Enumerable.Range(0, capacity + PcmAudioInput.FrameSamples).Select(index => (short)(index % 1000)).ToArray();

        var writing = input.WriteAsync(samples, TestContext.Current.CancellationToken).AsTask();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(writing.IsCompleted);

        var frame = new short[PcmAudioInput.FrameSamples];
        input.Read(frame);
        await writing.WaitAsync(Soon, TestContext.Current.CancellationToken);

        // Nothing lost, nothing out of order
        Assert.Equal(samples.Take(frame.Length), frame);
        var rest = new short[capacity];
        input.Read(rest);
        Assert.Equal(samples.Skip(frame.Length), rest);
    }

    [Fact]
    public async Task Clear_DropsTheSound_AndLetsAWaitingWriterOn()
    {
        var input = new PcmAudioInput(bufferLength: TimeSpan.FromMilliseconds(20));
        var writing = input.WriteAsync(new short[PcmAudioInput.SampleRate / 50 + 10],
            TestContext.Current.CancellationToken).AsTask();

        input.Clear();
        await writing.WaitAsync(Soon, TestContext.Current.CancellationToken);

        Assert.Equal(10, (int)(input.Buffered.TotalSeconds * PcmAudioInput.SampleRate + 0.5));
    }

    [Fact]
    public void Drained_IsRaisedOncePerGap()
    {
        var input = new PcmAudioInput();
        var drained = 0;
        input.Drained += () => drained++;
        var frame = new short[4];

        input.Write([1, 2, 3, 4, 5, 6]);
        input.Read(frame);
        Assert.Equal(0, drained);

        input.Read(frame);
        input.Read(frame);
        Assert.Equal(1, drained);

        input.Write([1]);
        input.Read(frame);
        Assert.Equal(2, drained);
    }

    [Fact]
    public async Task Microphone_HandsOutTenMillisecondsAtATime_PacedByTheClock()
    {
        var input = new PcmAudioInput();
        input.Write(Enumerable.Repeat((short)1000, PcmAudioInput.FrameSamples * 3).ToArray());
        using var microphone = new PcmMicrophone(input, volume: 0.5);
        var frames = new List<short[]>();
        microphone.SamplesReady += samples =>
        {
            lock (frames)
                frames.Add(samples.ToArray());
        };

        Assert.True(microphone.Start());
        await Task.Delay(500, TestContext.Current.CancellationToken);
        microphone.Dispose();

        lock (frames)
        {
            // About 50 in half a second; a loaded test machine may lag, but never runs ahead
            Assert.InRange(frames.Count, 25, 55);
            Assert.All(frames, frame => Assert.Equal(PcmAudioInput.FrameSamples, frame.Length));
            Assert.All(frames.Take(3), frame => Assert.All(frame, sample => Assert.Equal(500, sample)));
            Assert.All(frames.Skip(3), frame => Assert.All(frame, sample => Assert.Equal(0, sample)));
        }

        Assert.InRange(microphone.TakeLevel(), 0.01, 0.02);
    }
}
