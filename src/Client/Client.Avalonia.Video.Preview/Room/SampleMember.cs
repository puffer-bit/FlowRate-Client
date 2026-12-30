using System.Collections.Generic;
using Client.Core.Media;
using Shared.Enums.User;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Client.Avalonia.Video.Preview;

/// <param name="Stream">What the member shows; null for one who only watches and talks.</param>
internal sealed record SampleMember(string Name, SampleStream? Stream = null)
{
    public bool HasAvatar { get; init; } = true;
    public bool IsMicrophoneMuted { get; init; }
    public bool IsSoundMuted { get; init; }
    public bool IsAfk { get; init; }
    public string? AfkReason { get; init; }
    public UserKind Kind { get; init; }
}

/// <param name="Viewers">How many of the others watch it.</param>
/// <param name="Block">Why it cannot be watched here.</param>
internal sealed record SampleStream(MediaSourceType Source, WebRTCVideoCodecs Codec, int Viewers,
    VideoWatchBlock Block = VideoWatchBlock.None);

/// <summary>A made-up session of thirty: long and short names, every mark of a row, and several streams at once.</summary>
internal static class SampleMembers
{
    /// <summary>The first one is us.</summary>
    public static IReadOnlyList<SampleMember> All { get; } =
    [
        new("You"),
        new("Aurora", new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.H264, 24)),
        new("Максим", new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.AV1, 7)),
        new("PixelFox", new SampleStream(MediaSourceType.Camera, WebRTCVideoCodecs.H264, 0)),
        new("The One With A Really Long Nickname", new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.VP9, 3))
            { HasAvatar = false },
        new("Лиса", new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.H264, 1)) { IsMicrophoneMuted = true },
        new("Nightowl", new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.H265, 5, VideoWatchBlock.DecoderOff)),
        new("Borealis", new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.VP8, 2)),
        new("Катя") { IsMicrophoneMuted = true },
        new("Dmitry") { HasAvatar = false },
        new("Echo") { IsSoundMuted = true, IsMicrophoneMuted = true },
        new("Фёдор") { IsAfk = true, AfkReason = "Ушёл за чаем" },
        new("Glitch", new SampleStream(MediaSourceType.Camera, WebRTCVideoCodecs.VP9, 6)),
        new("Helga") { HasAvatar = false },
        new("Игорь") { IsMicrophoneMuted = true },
        new("Juniper", new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.AV1, 11)),
        new("Kraken") { IsAfk = true },
        new("Лев"),
        new("Moss") { HasAvatar = false },
        new("Нина"),
        new("Orbit") { IsMicrophoneMuted = true },
        new("Полина"),
        new("Quartz") { HasAvatar = false },
        new("Роман"),
        new("Saffron") { IsSoundMuted = true, IsMicrophoneMuted = true },
        new("Тимур"),
        new("Umbra"),
        new("Вера") { HasAvatar = false },
        new("Wren"),
        new("Music bot") { Kind = UserKind.Bot, HasAvatar = false }
    ];
}
