using System.Runtime.InteropServices;
using Client.Application.Ports;
using Client.Core.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class EncodedVideoInputTests
{
    private static readonly ScreenShareSettings Settings = new() { MaxHeight = 720, Framerate = 30 };

    [Fact]
    public void AStartedCaptureTellsTheFormat_AndSendsFromAKeyframeOn()
    {
        var input = new EncodedVideoInput();
        EncodedVideoFormat? started = null;
        input.Started += format => started = format;
        using var capture = input.CreateCapture(VideoCodec.VP8, Settings);
        var sent = new List<(byte[] Data, bool IsKeyFrame)>();
        capture.EncodedFrameReady += frame =>
        {
            var data = new byte[frame.Length];
            Marshal.Copy(frame.Data, data, 0, frame.Length);
            sent.Add((data, frame.IsKeyFrame));
        };

        // Nothing sends it before the start
        Assert.False(input.WriteFrame([1], isKeyFrame: true));
        Assert.Null(input.Format);

        Assert.True(capture.Start());
        Assert.Equal(new EncodedVideoFormat(VideoCodec.VP8, 720, 30, Settings.EffectiveBitrateKbps), started);
        Assert.Equal(started, input.Format);

        Assert.False(input.WriteFrame([2], isKeyFrame: false));
        Assert.True(input.WriteFrame([3, 4], isKeyFrame: true));
        Assert.True(input.WriteFrame([5], isKeyFrame: false));

        Assert.Equal([[3, 4], [5]], sent.Select(item => item.Data));
        Assert.Equal([true, false], sent.Select(item => item.IsKeyFrame));
    }

    [Fact]
    public void TheRequestsOfTheTransportReachTheHost()
    {
        var input = new EncodedVideoInput();
        var keyFrames = 0;
        var bitrates = new List<int>();
        input.KeyFrameRequested += () => keyFrames++;
        input.BitrateChanged += bitrates.Add;
        using var capture = input.CreateCapture(VideoCodec.H264, Settings);
        capture.Start();

        capture.SetBitrate(800);
        capture.RequestKeyFrame();
        // A burst while the keyframe is awaited is one request; an urgent one goes through
        capture.RequestKeyFrame();
        capture.RequestKeyFrame(isUrgent: true);

        Assert.Equal([800], bitrates);
        Assert.Equal(2, keyFrames);

        // Once the keyframe came, the next request goes through
        input.WriteFrame([1], isKeyFrame: true);
        capture.RequestKeyFrame();
        Assert.Equal(3, keyFrames);
    }

    [Fact]
    public void AReplacedCaptureLeavesTheInputToTheNewOne()
    {
        var input = new EncodedVideoInput();
        var events = new List<string>();
        input.Started += format => events.Add($"started {format.Codec}");
        input.Stopped += () => events.Add("stopped");

        var first = input.CreateCapture(VideoCodec.H264, Settings);
        first.Start();
        var second = input.CreateCapture(VideoCodec.AV1, Settings);
        var sent = 0;
        second.EncodedFrameReady += _ => sent++;
        second.Start();

        // Stopping the old one after the new one started touches nothing
        first.Dispose();
        Assert.True(input.WriteFrame([1], isKeyFrame: true));
        Assert.Equal(VideoCodec.AV1, input.Format?.Codec);

        second.Dispose();
        Assert.False(input.WriteFrame([1], isKeyFrame: true));
        Assert.Null(input.Format);

        Assert.Equal(1, sent);
        Assert.Equal(["started H264", "started AV1", "stopped"], events);
    }
}
