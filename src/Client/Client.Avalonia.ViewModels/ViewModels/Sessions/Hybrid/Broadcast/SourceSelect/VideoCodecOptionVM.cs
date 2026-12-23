using System;
using System.Collections.Generic;
using System.Linq;
using Client.Core.Media;
using ReactiveUI;
using Shared.Models.Media;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>A codec our picture can be sent in, with what is known of it on this device.</summary>
public sealed class VideoCodecOptionVM : ReactiveObject
{
    public VideoCodec Codec { get; }

    public string Label => Codec.DisplayName();

    /// <summary>Why the codec cannot be sent from here; null when it can.</summary>
    public string? BlockText { get; init; }

    public bool IsAvailable => BlockText == null;

    /// <summary>What encodes it and how that coped before, or why it cannot be sent; null when nothing is known.</summary>
    public string? Details
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsRecommended
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public bool IsSelected
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ReactiveCommand<RxVoid, RxVoid> SelectCommand { get; }

    public VideoCodecOptionVM(VideoCodec codec, Action<VideoCodecOptionVM>? select = null)
    {
        Codec = codec;
        SelectCommand = ReactiveCommand.Create(() => select?.Invoke(this));
    }

    /// <param name="recommended">The codec marked as recommended.</param>
    public static IReadOnlyList<VideoCodecOptionVM> CreateAll(MediaSourceType source, VideoCodec recommended) =>
        VideoSending.Codecs(source)
            .Select(codec => new VideoCodecOptionVM(codec) { IsRecommended = codec == recommended }).ToArray();
}
