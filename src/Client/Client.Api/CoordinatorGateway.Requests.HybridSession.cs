using Shared.Models.DataTransferObjects;
using Shared.Models.Media;
using Client.Api.Mappers;
using Shared.Models.Requests.SessionActions.HybridSession;
using Shared.Models.Responses.SessionActions.HybridSession;
using Client.Core.Sessions.Hybrid;

namespace Client.Api;

internal sealed partial class CoordinatorGateway
{
    public async Task<Dictionary<int, PeerModel>> GetAllHybridSessionPeers(int sessionId,
        Action<IReadOnlyDictionary<int, PeerModel>>? received)
    {
        var request = new HybridSessionPeerListRequest(sessionId);
        var response = await SendRequestAsync<HybridSessionPeerListResponse>(request,
            received == null ? null : answer => received(ToModels(answer.Peers)));

        return ToModels(response.Peers);
    }

    private static Dictionary<int, PeerModel> ToModels(Dictionary<int, PeerDTO> peers) =>
        peers.ToDictionary(pair => pair.Key, pair => pair.Value.ToModel());

    public Task ResumeHybridSession(int sessionId, string clientEpoch, Action<HybridSessionSnapshot> received) =>
        SendRequestAsync<HybridSessionResumeResponse>(
            new HybridSessionResumeRequest(sessionId) { ClientEpoch = clientEpoch },
            answer => received(new HybridSessionSnapshot(ToModels(answer.Peers),
                answer.Inbounds.Select(inbound => inbound.ToModel()).ToList(),
                answer.Outbounds.Select(outbound => outbound.ToModel()).ToList())));

    public async Task<TransportParameters?> JoinHybridSession(int sessionId, string clientEpoch, bool isCameraOnDemand,
        IReadOnlyList<Shared.Enums.WebRTC.WebRTCVideoCodecs>? decodedCodecs, InboundStreamSettings receiveSettings,
        bool isResumable)
    {
        var request = new HybridSessionJoinRequest(sessionId)
        {
            ClientEpoch = clientEpoch, IsCameraOnDemand = isCameraOnDemand,
            DecodedCodecs = decodedCodecs?.ToList(), ReceiveSettings = receiveSettings,
            IsResumable = isResumable
        };
        var response = await SendRequestAsync<HybridSessionJoinResponse>(request);

        return response.TransportData?.ToModel();
    }

    public Task ConnectHybridSessionTransport(int sessionId, DtlsParameters dtlsParameters) =>
        SendRequestAsync<HybridSessionConnectTransportResponse>(
            new HybridSessionConnectTransportRequest(sessionId) { DTLSParameters = dtlsParameters.ToDto() });

    public async Task<OutboundTrack> StartVideoShareInHybridSession(int sessionId, OutboundOffer offer) =>
        (await SendRequestAsync<HybridSessionStartVideoResponse>(new HybridSessionStartVideoRequest(sessionId, offer)))
        .Outbound.ToModel();

    public Task StopVideoShareInHybridSession(int sessionId) =>
        SendRequestAsync<HybridSessionStopVideoResponse>(new HybridSessionStopVideoRequest(sessionId));

    public async Task<OutboundTrack> StartVoiceShareInHybridSession(int sessionId, OutboundOffer offer) =>
        (await SendRequestAsync<HybridSessionStartVoiceResponse>(new HybridSessionStartVoiceRequest(sessionId, offer)))
        .Outbound.ToModel();

    public Task StopVoiceShareInHybridSession(int sessionId) =>
        SendRequestAsync<HybridSessionStopVoiceResponse>(new HybridSessionStopVoiceRequest(sessionId));

    public async Task<ScreenShareOutbounds> StartScreenShareInHybridSession(int sessionId, OutboundOffer offer,
        OutboundOffer? audioOffer)
    {
        var request = new HybridSessionStartScreenShareRequest(sessionId, offer, audioOffer);
        var response = await SendRequestAsync<HybridSessionStartScreenShareResponse>(request);

        return new ScreenShareOutbounds(response.Outbound.ToModel(), response.AudioOutbound?.ToModel());
    }

    public Task StopScreenShareInHybridSession(int sessionId, bool isRestarting) =>
        SendRequestAsync<HybridSessionStopScreenShareResponse>(new HybridSessionStopScreenShareRequest(sessionId, isRestarting));

    public async Task<ScreenShareInbounds?> SetVideoWatchInHybridSession(int sessionId, int userId,
        MediaSourceType source, bool isWatching)
    {
        var request = new HybridSessionSetScreenShareWatchRequest(sessionId, userId, isWatching, source);
        var response = await SendRequestAsync<HybridSessionSetScreenShareWatchResponse>(request);

        return response.Inbound is { } inbound
            ? new ScreenShareInbounds(inbound.ToModel(), response.AudioInbound?.ToModel())
            : null;
    }

    public Task ResumeInboundsInHybridSession(int sessionId, IReadOnlyList<string> inboundIds) =>
        SendRequestAsync<HybridSessionResumeInboundsResponse>(
            new HybridSessionResumeInboundsRequest(sessionId, inboundIds.ToList()));

    public Task SetMicrophoneMuteInHybridSession(int sessionId, bool isMuted) =>
        SendRequestAsync<HybridSessionSetMicrophoneMuteResponse>(
            new HybridSessionSetMicrophoneMuteRequest(sessionId, isMuted));

    public Task SetSoundMuteInHybridSession(int sessionId, bool isMuted) =>
        SendRequestAsync<HybridSessionSetSoundMuteResponse>(new HybridSessionSetSoundMuteRequest(sessionId, isMuted));

    public Task SetAfkInHybridSession(int sessionId, bool isAfk, string? reason) =>
        SendRequestAsync<HybridSessionSetAfkResponse>(
            new HybridSessionSetAfkRequest(sessionId, isAfk, isAfk ? reason : null));

    public Task SetMediaSubscriptionInHybridSession(int sessionId, bool voices, bool cameras) =>
        SendRequestAsync<HybridSessionSetMediaSubscriptionResponse>(
            new HybridSessionSetMediaSubscriptionRequest(sessionId, voices, cameras));

    public Task PokeInHybridSession(int sessionId, int userId, string? message) =>
        SendRequestAsync<HybridSessionPokeResponse>(new HybridSessionPokeRequest(sessionId, userId, message));
}
