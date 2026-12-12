using System.Collections.Generic;
using System.Linq;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Shared.Models.Media;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>A codec our picture can be sent in, or the automatic choice.</summary>
/// <param name="Codec">Null for the automatic choice.</param>
public sealed record VideoCodecOptionVM(VideoCodec? Codec, string Label)
{
    /// <param name="automatic">The codec the automatic choice comes to, or null where it is not known yet.</param>
    public static IReadOnlyList<VideoCodecOptionVM> CreateAll(MediaSourceType source, VideoCodec? automatic) =>
        VideoSending.Codecs(source).Select(codec => new VideoCodecOptionVM(codec, codec.DisplayName()))
            .Prepend(new VideoCodecOptionVM(null, automatic is { } codec
                ? Strings.Format("source.codec.auto", ("codec", codec.DisplayName()))
                : Strings.Get("settings.video.automatic")))
            .ToArray();
}
