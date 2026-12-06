using System.Runtime.InteropServices;
using Client.Application.Ports;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.LibWebRTC.Transport;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Xunit;

namespace Client.Application.Tests;

public sealed class EncodedVideoReceivingTests
{
    private static InboundTrack Video(string id, int userId, MediaSourceType source, string mimeType) => new()
    {
        Id = id, UserId = userId, SSRC = (uint)userId * 10 + (uint)source, SourceType = source, MediaType = MediaType.Video,
        MimeType = mimeType, PayloadType = 96, ClockRate = 90000
    };

    [Fact]
    public void ThePicturesOfScreensAndCameras_AreHandedOutEncodedWithoutAMediaEngine()
    {
        var receiver = new Receiver();
        using var transport = new LibWebRTCTransport(7, _ => new VoiceAudioReceivingTests.FakePeer(),
            NullLogger<LibWebRTCTransport>.Instance, videoReceiver: receiver);
        var received = new List<(int UserId, MediaSourceType Source, VideoCodec Codec, byte[] Data, bool IsKeyFrame)>();
        transport.EncodedVideoReceived += (userId, source, packet) =>
            received.Add((userId, source, packet.Codec, packet.Data.ToArray(), packet.IsKeyFrame));

        var screen = Video("screen", 5, MediaSourceType.Screen, "video/H264");
        var camera = Video("camera", 6, MediaSourceType.Camera, "video/VP8");
        transport.RegisterInbound(screen, 1);
        transport.RegisterInbound(camera, 1);

        receiver.Deliver(screen.SSRC, [1, 2, 3], isKeyFrame: true);
        receiver.Deliver(camera.SSRC, [4], isKeyFrame: false);

        Assert.Equal(2, received.Count);
        Assert.Equal((5, MediaSourceType.Screen, VideoCodec.H264, true), (received[0].UserId, received[0].Source,
            received[0].Codec, received[0].IsKeyFrame));
        Assert.Equal([1, 2, 3], received[0].Data);
        Assert.Equal((6, MediaSourceType.Camera, VideoCodec.VP8), (received[1].UserId, received[1].Source, received[1].Codec));

        var asked = receiver.KeyFrameRequests.Count;
        Assert.True(transport.RequestKeyFrame(6, MediaSourceType.Camera));
        Assert.Equal(camera.SSRC, receiver.KeyFrameRequests.Skip(asked).Single());
        Assert.False(transport.RequestKeyFrame(6, MediaSourceType.Screen));
    }

    private sealed class Receiver : IEncodedVideoReceiver
    {
        private readonly Dictionary<uint, Action<EncodedVideoFrame>> _streams = [];

        public List<uint> KeyFrameRequests { get; } = [];

        public IDisposable Receive(uint ssrc, Action<EncodedVideoFrame> onFrame)
        {
            lock (_streams)
                _streams[ssrc] = onFrame;

            return new Unsubscribe(() =>
            {
                lock (_streams)
                    _streams.Remove(ssrc);
            });
        }

        public void RequestKeyFrame(uint ssrc)
        {
            lock (KeyFrameRequests)
                KeyFrameRequests.Add(ssrc);
        }

        public void Deliver(uint ssrc, byte[] data, bool isKeyFrame)
        {
            Action<EncodedVideoFrame>? onFrame;

            lock (_streams)
                onFrame = _streams.GetValueOrDefault(ssrc);

            var handle = GCHandle.Alloc(data, GCHandleType.Pinned);

            try
            {
                onFrame?.Invoke(new EncodedVideoFrame(handle.AddrOfPinnedObject(), data.Length, 0, isKeyFrame));
            }
            finally
            {
                handle.Free();
            }
        }

        private sealed class Unsubscribe(Action action) : IDisposable
        {
            public void Dispose() => action();
        }
    }
}
