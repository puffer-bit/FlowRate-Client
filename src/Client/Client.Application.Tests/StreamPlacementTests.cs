using Client.Application.Coordinator.Users;
using Client.Core.Users;
using Client.ViewModels.Sessions.Hybrid;
using Xunit;

namespace Client.Application.Tests;

public sealed class StreamPlacementTests
{
    [Fact]
    public Task APictureIsShownWhileAnyViewThatDrawsItCanBeSeen() => TestUiThread.RunAsync(() =>
    {
        var told = new List<bool>();
        var stream = new ScreenStreamVM(1, false, "user", new Playback(), (_, _) => { }, _ => { })
        {
            PictureShownChanged = changed => told.Add(changed.IsPictureShown)
        };
        var tile = new object();
        var window = new object();

        stream.SetShownBy(tile, true);
        // The window takes over before the tile lets go
        stream.SetShownBy(window, true);
        stream.SetShownBy(tile, false);

        Assert.True(stream.IsPictureShown);
        Assert.Equal([true], told);

        stream.SetShownBy(window, false);

        Assert.False(stream.IsPictureShown);
        Assert.Equal([true, false], told);
    });

    [Fact]
    public Task AStreamWithoutADecoderNamesItsCodecAndIsNotWatched() => TestUiThread.RunAsync(() =>
    {
        var stream = new ScreenStreamVM(1, false, "user", new Playback(), (_, _) => { }, _ => { })
        {
            Codec = Shared.Enums.WebRTC.WebRTCVideoCodecs.AV1,
            WatchBlock = Client.Core.Media.VideoWatchBlock.NoDecoder
        };

        Assert.True(stream.IsWatchBlocked);
        Assert.Contains("AV1", stream.WatchBlockText);
        Assert.False(((System.Windows.Input.ICommand)stream.WatchCommand).CanExecute(null));
    });

    [Fact]
    public Task ThePlacementCommandsAskTheSession() => TestUiThread.RunAsync(() =>
    {
        var asked = new List<StreamPlacement>();
        var stream = new ScreenStreamVM(1, false, "user", new Playback(), (_, _) => { }, _ => { })
        {
            CanPopOut = true,
            RequestPlacement = (_, placement) => asked.Add(placement)
        };

        stream.PopOutCommand.Execute().Subscribe();
        stream.PictureInPictureCommand.Execute().Subscribe();
        stream.ReturnToTileCommand.Execute().Subscribe();

        Assert.Equal([StreamPlacement.Window, StreamPlacement.PictureInPicture, StreamPlacement.Tile], asked);
        Assert.True(stream.IsInTile);
    });

    private sealed class Playback : IPeerPlaybackService
    {
        public event Action<int, PeerAudioChannel, PeerPlayback>? Changed { add { } remove { } }
        public Task LoadAsync(string coordinatorInstanceId, IReadOnlyCollection<int> userIds) => Task.CompletedTask;
        public PeerPlayback Get(int userId, PeerAudioChannel channel) => PeerPlayback.Default;
        public void Set(int userId, PeerAudioChannel channel, PeerPlayback playback) { }
    }
}
