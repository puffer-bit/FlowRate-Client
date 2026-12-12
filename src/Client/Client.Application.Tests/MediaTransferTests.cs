using System.Reflection;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.Application.Settings;
using Client.Core.Coordinator;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Settings;
using Client.Core.Users;
using Client.LibWebRTC.Transport;
using Client.ViewModels.Settings.Pages;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models.Media;
using Shared.Protocol;
using Xunit;
using Stub = Client.Application.Tests.HybridSessionNodeWaitingTests.Stub;

namespace Client.Application.Tests;

/// <summary>The settings in effect are of the whole application, so nothing that reads them runs beside these.</summary>
[CollectionDefinition(nameof(MediaTransferTests), DisableParallelization = true)]
public sealed class MediaTransferCollection;

[Collection(nameof(MediaTransferTests))]
public sealed class MediaTransferTests : IDisposable
{
    public void Dispose() => MediaTransferSettings.Apply(new MediaTransferSettings());

    private sealed class Service : IMediaTransferService
    {
        public List<MediaTransferSettings> Saved { get; } = [];
        public Task ApplyAsync() => Task.CompletedTask;

        public Task SaveSettingsAsync(MediaTransferSettings settings)
        {
            Saved.Add(settings);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void Normalize_KeepsTheAutomaticBuffer_AndHoldsTheRestToTheLimits()
    {
        var settings = new MediaTransferSettings { VideoBufferMs = 0, VoiceBufferMs = 5, KeyFrameRequestDelayMs = 99_999 }.Normalize();

        Assert.Equal((0, 20, 10_000), (settings.VideoBufferMs, settings.VoiceBufferMs, settings.KeyFrameRequestDelayMs));
    }

    [Fact]
    public async Task OpeningSavesNothing_AChangeIsSaved_AndEachPageResetsItsPart()
    {
        MediaTransferSettings.Apply(new MediaTransferSettings { VideoBufferMs = 200, VoiceBufferMs = 100, IsFecEnabled = false });
        var service = new Service();
        var transfer = new MediaTransferVM(service);
        Assert.Empty(service.Saved);

        transfer.IsVideoNackEnabled = false;
        Assert.Equal(MediaTransferSettings.Current with { IsVideoNackEnabled = false }, Assert.Single(service.Saved));

        await transfer.ResetVideoAsync();
        Assert.Equal(new MediaTransferSettings { VoiceBufferMs = 100, IsFecEnabled = false }, service.Saved[^1]);

        await transfer.ResetAudioAsync();
        Assert.Equal(new MediaTransferSettings(), service.Saved[^1]);
        Assert.Equal(3, service.Saved.Count);
    }

    [Fact]
    public void TheBuffersReachEverySection_AtOnceWhenTheyChange_AndTheSoundOfAScreenFollowsItsPicture()
    {
        MediaTransferSettings.Apply(new MediaTransferSettings { VoiceBufferMs = 60, VideoBufferMs = 300 });
        var peer = new VoiceAudioReceivingTests.FakePeer();
        var transport = new LibWebRTCTransport(7, listener =>
        {
            peer.Listener = listener;
            return peer;
        }, NullLogger<LibWebRTCTransport>.Instance);
        transport.RegisterInbound(VoiceAudioReceivingTests.Inbound("voice", 5, MediaSourceType.Microphone), 1);
        transport.RegisterInbound(VoiceAudioReceivingTests.Inbound("screen-sound", 6, MediaSourceType.Screen), 1);
        Assert.True(transport.Connect(VoiceAudioReceivingTests.Parameters));
        Assert.Empty(peer.Buffers);

        // The receivers are there only once the round is over
        peer.Listener.OnNegotiated("v=0\r\n");
        Assert.Equal([60, 300], peer.Buffers.Select(buffer => buffer.MinDelayMs));

        peer.Buffers.Clear();
        MediaTransferSettings.Apply(new MediaTransferSettings());
        Assert.Equal([0, 0], peer.Buffers.Select(buffer => buffer.MinDelayMs));

        transport.Dispose();
        peer.Buffers.Clear();
        MediaTransferSettings.Apply(new MediaTransferSettings { VoiceBufferMs = 100 });
        Assert.Empty(peer.Buffers);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSettingsGoWithEveryOffer_WhereTheServerTakesThem(bool isSupported)
    {
        MediaTransferSettings.Apply(new MediaTransferSettings { KeyFrameRequestDelayMs = 250, IsFecEnabled = false, IsAudioNackEnabled = true });
        var offers = new Dictionary<string, OutboundStreamSettings?>();
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        ((Stub)(object)coordinator).Call = (name, args) =>
        {
            switch (name)
            {
                case "get_CoordinatorModel":
                    return new CoordinatorSessionModel { Features = isSupported ? [ServerFeatures.StreamSettings] : [] };
                case nameof(ICoordinatorSession.GetCurrentUser):
                    return new UserModel { Id = 1, CoordinatorInstanceId = "c", Username = "me" };
                case nameof(ICoordinatorSession.StartVoiceShareInHybridSession):
                    offers["voice"] = ((OutboundOffer)args![1]!).Settings;
                    return Task.FromResult(new RequestResult<OutboundTrack>(Track("voice", MediaType.Audio, MediaSourceType.Microphone)));
                case nameof(ICoordinatorSession.StartScreenShareInHybridSession):
                    offers["screen"] = ((OutboundOffer)args![1]!).Settings;
                    offers["sound"] = ((OutboundOffer)args[2]!).Settings;
                    return Task.FromResult(new RequestResult<ScreenShareOutbounds?>(new ScreenShareOutbounds(
                        Track("screen", MediaType.Video, MediaSourceType.Screen), Track("sound", MediaType.Audio, MediaSourceType.Screen))));
                default:
                    throw new NotSupportedException(name);
            }
        };
        var transport = DispatchProxy.Create<IWebRTCTransport, Stub>();
        ((Stub)(object)transport).Call = (name, args) => name switch
        {
            nameof(IWebRTCTransport.StartOutboundsAsync) =>
                Publish((IReadOnlyList<OutboundStart>)args![0]!, (PublishOutbounds)args[1]!),
            nameof(IWebRTCTransport.SetOutboundMuted) => true,
            _ => null
        };
        var factory = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
        ((Stub)(object)factory).Call = (_, _) => transport;
        using var session = new HybridSession(new HybridSessionModel
        {
            Id = 7, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid, EngineType = WebRTCEngine.Mediasoup
        }, coordinator, factory, NullLogger<HybridSession>.Instance);

        Assert.True((await session.StartVoiceShareAsync(new ToneAudioInput(), 1)).IsSuccess);
        Assert.True((await session.StartScreenShareAsync(new MonitorVideoInput(1), new ScreenShareSettings(), new ToneAudioInput())).IsSuccess);

        Assert.Equal(new InboundStreamSettings { IsAudioNackEnabled = true }, session.ReceiveSettings);
        if (!isSupported)
        {
            Assert.All(offers.Values, Assert.Null);
            return;
        }

        Assert.Equal(new OutboundStreamSettings { IsFecEnabled = false, IsDtxEnabled = true }, offers["voice"]);
        Assert.Equal(new OutboundStreamSettings { IsFecEnabled = false }, offers["sound"]);
        Assert.Equal(250, offers["screen"]!.KeyFrameRequestDelayMs);
    }

    private static async Task<IReadOnlyList<OutboundTrack?>> Publish(IReadOnlyList<OutboundStart> starts, PublishOutbounds publish) =>
        await publish(starts.Select((_, index) => new OutboundOffer { Mid = $"{index}", SSRC = (uint)index + 1, Codecs = [] }).ToArray())
        ?? starts.Select(_ => (OutboundTrack?)null).ToArray();

    private static OutboundTrack Track(string id, MediaType type, MediaSourceType source) => new()
    {
        Id = id, UserId = 1, SSRC = 1, SourceType = source, MediaType = type, MimeType = type == MediaType.Audio ? "audio/opus" : "video/H264",
        PayloadType = 96, ClockRate = 90000
    };
}
