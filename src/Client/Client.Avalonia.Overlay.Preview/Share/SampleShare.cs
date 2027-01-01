using System.Collections.Generic;
using System.Linq;
using Client.Avalonia.Controls.Media;
using Client.Core.Media;
using Client.ViewModels.Sessions.Hybrid;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>
/// Our own share without a session: the view model of the client for its tile, its bar and its windows. UI thread,
/// except <see cref="PushFrame"/>.
/// </summary>
internal sealed class SampleShare
{
    private const int OwnId = 1;
    private static readonly string[] Viewers = ["Aurora", "Максим", "PixelFox", "Лиса"];

    /// <param name="drawing">As a viewer has it: in the lab we draw on our own share.</param>
    public SampleShare(StreamDrawingVM drawing)
    {
        Stream = new ScreenStreamVM(OwnId, true, "You", new SamplePlayback(), SetWatched, _ => { })
        {
            SourceType = MediaSourceType.Screen,
            Codec = WebRTCVideoCodecs.H264,
            CanPopOut = true,
            Drawing = drawing,
            RequestPlacement = (stream, placement) => stream.Placement = placement
        };
        Stream.SetViewers(Viewers.Select((name, index) => new ScreenViewerItem(OwnId + 1 + index, name, null)));
        Stream.IsWatched = true;
    }

    public ScreenStreamVM Stream { get; }

    /// <summary>What the list of tiles shows.</summary>
    public IReadOnlyList<ScreenStreamVM> Streams => [Stream];

    /// <summary>Gives a frame to the tile or the window. Any thread.</summary>
    public void PushFrame(RawVideoFrame frame)
    {
        if (Stream.IsWatched)
            Stream.PushFrame(frame);
    }

    // The window closes with the placement, before the picture is gone
    private static void SetWatched(ScreenStreamVM stream, bool isWatched)
    {
        stream.IsWatched = isWatched;

        if (isWatched)
            return;

        stream.Placement = StreamPlacement.Tile;
        stream.Clear();
    }
}
