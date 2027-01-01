using Shared.Models.DataTransferObjects;
using Client.Core.Sessions.Hybrid;

namespace Client.Api.Mappers;

internal static class PeerMapper
{
    public static PeerModel ToModel(this PeerDTO dto)
    {
        if (dto == null)
            throw new ArgumentNullException(nameof(dto));

        return new PeerModel
        {
            UserId = dto.UserId,
            State = dto.State,
            IsConnected = dto.IsConnected,
            IsApproved = dto.IsApproved,
            IsRejected = dto.IsRejected,
            IsMicrophoneMuted = dto.IsMicrophoneMuted,
            IsSoundMuted = dto.IsSoundMuted,
            IsAfk = dto.IsAfk,
            AfkReason = dto.IsAfk ? dto.AfkMessage : null,
            IsScreenShareActive = dto.IsScreenShareActive,
            IsScreenAudioActive = dto.IsScreenAudioActive,
            ScreenShareStream = dto.ScreenShareStream ?? new() { Profile = dto.ScreenShareProfile },
            IsCameraActive = dto.IsVideoShareActive,
            CameraStream = dto.VideoShareStream ?? new() { Profile = dto.VideoShareProfile },
            DecodedCodecs = dto.DecodedCodecs,
            IsListening = dto.IsListening,
            IsScreenDrawingAllowed = dto.IsScreenDrawingAllowed,
            WatchedScreenShares = dto.WatchedScreenShares.ToArray()
        };
    }
}
