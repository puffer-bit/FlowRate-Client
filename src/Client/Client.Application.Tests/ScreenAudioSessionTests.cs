using System.Reflection;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

public sealed class ScreenAudioSessionTests
{
    private static readonly OutboundTrack ScreenTrack = new()
    {
        Id = "screen", UserId = 1, SSRC = 31, SourceType = MediaSourceType.Screen,
        MediaType = MediaType.Video, MimeType = "video/H264", PayloadType = 102, ClockRate = 90000
    };

    private static readonly OutboundTrack ScreenAudioTrack = new()
    {
        Id = "screen-audio", UserId = 1, SSRC = 41, SourceType = MediaSourceType.Screen,
        MediaType = MediaType.Audio, MimeType = "audio/opus", PayloadType = 111, ClockRate = 48000, Channels = 2
    };

    private static OutboundOffer Offer(string mid, uint ssrc) => new()
    {
        Mid = mid, SSRC = ssrc, Codecs = [new OfferedCodec { MimeType = "video/H264", PayloadType = 102, ClockRate = 90000 }]
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SoundTurnedOnDuringAShare_IsOfferedWithThePictureOfTheShare(bool isTaken)
    {
        var requests = new List<(OutboundOffer Offer, OutboundOffer? AudioOffer)>();
        var stops = 0;
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        ((Stub)(object)coordinator).Call = (name, args) =>
        {
            switch (name)
            {
                case nameof(ICoordinatorSession.StartScreenShareInHybridSession):
                    var audioOffer = (OutboundOffer?)args![2];
                    requests.Add(((OutboundOffer)args[1]!, audioOffer));
                    return Task.FromResult(audioOffer != null && !isTaken
                        ? new RequestResult<ScreenShareOutbounds>(ErrorCode.SFUError)
                        : new RequestResult<ScreenShareOutbounds>(
                            new ScreenShareOutbounds(ScreenTrack, audioOffer != null ? ScreenAudioTrack : null)));
                case nameof(ICoordinatorSession.StopScreenShareInHybridSession):
                    stops++;
                    return Task.FromResult(RequestResult.Success);
                case "get_CoordinatorModel":
                    return null;
                default:
                    throw new NotSupportedException(name);
            }
        };

        var transport = DispatchProxy.Create<IWebRTCTransport, Stub>();
        var round = 0;
        ((Stub)(object)transport).Call = (name, args) => name switch
        {
            nameof(IWebRTCTransport.StartOutboundsAsync) => Publish((PublishOutbounds)args![1]!, ++round),
            nameof(IWebRTCTransport.ReplaceOutbound) => true,
            nameof(IWebRTCTransport.SetOutboundPreviewShown) or nameof(IWebRTCTransport.SetOutboundPreviewHeight)
                or nameof(IWebRTCTransport.StopOutbound) or nameof(IWebRTCTransport.SetInboundVoiceMuted)
                or nameof(IWebRTCTransport.SetOutboundMuted) or nameof(IDisposable.Dispose) => null,
            _ => throw new NotSupportedException(name)
        };
        var factory = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
        ((Stub)(object)factory).Call = (_, _) => transport;
        var model = new HybridSessionModel
        {
            Id = 7, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid, EngineType = WebRTCEngine.Mediasoup
        };

        using var session = new HybridSession(model, coordinator, factory, NullLogger<HybridSession>.Instance);
        Assert.True((await session.StartScreenShareAsync(new TestPatternVideoInput(), new ScreenShareSettings())).IsSuccess);

        var result = await session.ChangeScreenShareAsync(new TestPatternVideoInput(),
            new ScreenShareSettings { IsAudioEnabled = true }, new ToneAudioInput());

        // The picture goes on whether the sound was taken or not
        Assert.True(result.IsSuccess);
        Assert.True(session.IsScreenShareStarted);
        Assert.Equal(0, stops);
        Assert.Equal(2, requests.Count);
        Assert.Null(requests[0].AudioOffer);
        Assert.Equal(requests[0].Offer, requests[1].Offer);
        Assert.Equal(42u, requests[1].AudioOffer!.SSRC);
    }

    // Round 1 offers the picture, round 2 the sound
    private static async Task<IReadOnlyList<OutboundTrack?>> Publish(PublishOutbounds publish, int round)
    {
        var tracks = await publish([round == 1 ? Offer("1", 31) : Offer("2", 42)]);
        return tracks ?? [null];
    }
}
