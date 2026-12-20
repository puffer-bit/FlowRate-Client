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

/// <summary>What a session does when the capture of a running screen share fails.</summary>
public sealed class ScreenFailureSessionTests
{
    private static OutboundTrack Track(string id, MediaType type) => new()
    {
        Id = id, UserId = 1, SSRC = 31, SourceType = MediaSourceType.Screen, MediaType = type,
        MimeType = type == MediaType.Video ? "video/H264" : "audio/opus", PayloadType = 102, ClockRate = 90000
    };

    private static OutboundOffer Offer(string mid) => new()
    {
        Mid = mid, SSRC = 31, Codecs = [new OfferedCodec { MimeType = "video/H264", PayloadType = 102, ClockRate = 90000 }]
    };

    private static (HybridSession Session, Stub Coordinator, Stub Transport) Create(Action<Stub>? onPublished = null)
    {
        var coordinator = DispatchProxy.Create<ICoordinatorSession, Stub>();
        var transport = DispatchProxy.Create<IWebRTCTransport, Stub>();
        var transportStub = (Stub)(object)transport;
        ((Stub)(object)coordinator).Call = (name, _) => name switch
        {
            nameof(ICoordinatorSession.StartScreenShareInHybridSession) => Task.FromResult(
                new RequestResult<ScreenShareOutbounds>(new ScreenShareOutbounds(Track("screen", MediaType.Video),
                    Track("sound", MediaType.Audio)))),
            nameof(ICoordinatorSession.StopScreenShareInHybridSession) => Task.FromResult(RequestResult.Success),
            "get_CoordinatorModel" => null,
            _ => throw new NotSupportedException(name)
        };
        transportStub.Call = (name, args) => name switch
        {
            nameof(IWebRTCTransport.StartOutboundsAsync) => Publish((PublishOutbounds)args![1]!),
            nameof(IWebRTCTransport.SetOutboundPreviewShown) or nameof(IWebRTCTransport.SetOutboundPreviewHeight)
                or nameof(IWebRTCTransport.StopOutbound) or nameof(IWebRTCTransport.SetInboundVoiceMuted)
                or nameof(IDisposable.Dispose) => null,
            _ => throw new NotSupportedException(name)
        };
        var factory = DispatchProxy.Create<IWebRTCTransportFactory, Stub>();
        ((Stub)(object)factory).Call = (_, _) => transport;
        var model = new HybridSessionModel
        {
            Id = 7, Name = "room", Capacity = 10, SessionType = SessionType.Hybrid, EngineType = WebRTCEngine.Mediasoup
        };

        return (new HybridSession(model, coordinator, factory, NullLogger<HybridSession>.Instance),
            (Stub)(object)coordinator, transportStub);

        async Task<IReadOnlyList<OutboundTrack?>> Publish(PublishOutbounds publish)
        {
            var tracks = await publish([Offer("1"), Offer("2")]);
            onPublished?.Invoke(transportStub);
            return tracks ?? [null, null];
        }
    }

    private static Task<RequestResult> Start(HybridSession session) => session.StartScreenShareAsync(
        new TestPatternVideoInput(), new ScreenShareSettings { IsAudioEnabled = true }, new ToneAudioInput());

    private static Task<HybridSessionError> NextError(HybridSession session)
    {
        var told = new TaskCompletionSource<HybridSessionError>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ErrorOccurred += error => told.TrySetResult(error);
        return told.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task FailedPicture_StopsTheShareAndIsTold()
    {
        var (session, coordinator, transport) = Create();
        using (session)
        {
            Assert.True((await Start(session)).IsSuccess);
            var error = NextError(session);

            transport.RaiseEvent(nameof(IWebRTCTransport.VideoCaptureFailed), "screen", "GstVaH264Enc: encoding failed");

            var failure = await error;
            Assert.Equal(HybridSessionErrorKind.ScreenCaptureFailed, failure.Kind);
            Assert.Equal("GstVaH264Enc: encoding failed", failure.Details);
            Assert.False(session.IsScreenShareStarted);
            Assert.Single(coordinator.Calls, nameof(ICoordinatorSession.StopScreenShareInHybridSession));

            // Shown again afterwards, it is not taken for failed
            Assert.True((await Start(session)).IsSuccess);
            Assert.True(session.IsScreenShareStarted);
        }
    }

    [Fact]
    public async Task FailedSound_IsToldAndLeavesThePicture()
    {
        var (session, coordinator, transport) = Create();
        using (session)
        {
            Assert.True((await Start(session)).IsSuccess);
            var error = NextError(session);

            transport.RaiseEvent(nameof(IWebRTCTransport.ScreenSoundFailed), "sound");

            Assert.Equal(HybridSessionErrorKind.ScreenSoundFailed, (await error).Kind);
            Assert.True(session.IsScreenShareStarted);
            Assert.DoesNotContain(nameof(ICoordinatorSession.StopScreenShareInHybridSession), coordinator.Calls);
        }
    }

    [Fact]
    public async Task PictureFailedWhileStarting_DoesNotLeaveTheShareRunning()
    {
        // Right after the capture started, before the session knows the track as its screen
        var (session, coordinator, _) = Create(transport =>
            transport.RaiseEvent(nameof(IWebRTCTransport.VideoCaptureFailed), "screen", "GstVaH264Enc: encoding failed"));
        using (session)
        {
            Assert.Equal(ErrorCode.UnsupportedMedia, (await Start(session)).Error);
            Assert.False(session.IsScreenShareStarted);
            Assert.Single(coordinator.Calls, nameof(ICoordinatorSession.StopScreenShareInHybridSession));
        }
    }
}
