using Client.Application.Ports;
using Xunit;

namespace Client.Application.Tests;

public sealed class PcmAudioInputTests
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

    [Fact]
    public void ForTheScreen_StereoStaysStereo_AndMonoIsHeardOnBothSides()
    {
        var stereo = new PcmAudioInput(channels: 2);
        stereo.Write([100, 300, -50, -150]);
        var frame = new short[6];

        Assert.True(stereo.Read(frame, 2));
        Assert.Equal([100, 300, -50, -150, 0, 0], frame);

        var mono = new PcmAudioInput();
        mono.Write([7, 8]);

        Assert.True(mono.Read(frame, 2));
        Assert.Equal([7, 7, 8, 8, 0, 0], frame);
    }

    [Fact]
    public void Stereo_WrapsAroundTheRing_InWholeFrames()
    {
        // 20 ms: 960 frames of two samples
        var input = new PcmAudioInput(channels: 2, bufferLength: TimeSpan.FromMilliseconds(20));
        var block = Enumerable.Range(0, 1400).Select(index => (short)index).ToArray();
        Assert.Equal(1400, input.Write(block));

        var taken = new short[1000];
        input.Read(taken, 2);

        // The next write goes around the end of the ring
        var more = Enumerable.Range(1400, 800).Select(index => (short)index).ToArray();
        Assert.Equal(800, input.Write(more));

        var rest = new short[1200];
        Assert.True(input.Read(rest, 2));
        Assert.Equal(Enumerable.Range(1000, 1200).Select(index => (short)index), rest);
    }

    [Fact]
    public async Task ScreenCapture_HandsOutStereoPiecesOf10Ms()
    {
        var input = new PcmAudioInput(channels: 2);
        input.Write([5, 6]);
        using var capture = new PcmAudioCapture(input);
        var pieces = new System.Collections.Concurrent.ConcurrentQueue<short[]>();
        capture.SamplesReady += samples => pieces.Enqueue(samples.ToArray());

        Assert.True(capture.Start());

        var deadline = DateTime.UtcNow + Soon;
        while (pieces.Count < 2)
        {
            Assert.True(DateTime.UtcNow < deadline, "No sound came");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(pieces.TryDequeue(out var first));
        Assert.Equal(PcmAudioInput.FrameSamples * 2, first.Length);
        Assert.Equal([5, 6, 0], first[..3]);
    }
}
