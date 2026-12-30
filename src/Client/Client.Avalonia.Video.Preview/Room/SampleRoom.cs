using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Client.Analyzers.Streams;
using Client.Avalonia.Controls.Media;
using Client.Core.Media;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.ViewModels.Sessions.Hybrid;
using Client.ViewModels.Sessions.List;
using ReactiveUI;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Enums.WebRTC;
using Shared.Models.Media;

namespace Client.Avalonia.Video.Preview;

/// <summary>
/// A session without a server: the view models of the client for made-up members and their streams. Watching,
/// expanding and moving a picture go by the rules of the session in the client (HybridWatchVM). UI thread, except
/// <see cref="PushPattern"/> and <see cref="PushCapture"/>.
/// </summary>
internal sealed class SampleRoom
{
    private const int OwnId = 1;
    private const int Speakers = 3;

    private readonly SamplePlayback _playback = new();
    private readonly ReactiveCommand<int, ReactiveUI.Primitives.RxVoid> _viewProfile = ReactiveCommand.Create<int>(_ => { });
    private readonly IReadOnlyList<ScreenStreamVM> _streams;
    private readonly ScreenStreamVM _own;
    private readonly TimeProvider _time = TimeProvider.System;
    private readonly long _started;

    public SampleRoom()
    {
        _started = _time.GetTimestamp();

        var members = SampleMembers.All.Select((member, index) => (Id: OwnId + index, Member: member)).ToList();
        Peers = members.Select(item => CreatePeer(item.Id, item.Member)).ToList();
        _streams = members.Where(item => item.Member.Stream != null)
            .Select(item => CreateStream(item.Id, item.Member, item.Member.Stream!)).ToList();
        _own = CreateStream(OwnId, SampleMembers.All[0],
            new SampleStream(MediaSourceType.Screen, WebRTCVideoCodecs.H264, 4));

        ShowStreams(_streams);
        SetWatched(_streams[0], true);
    }

    public IReadOnlyList<PeerVM> Peers { get; }

    /// <summary>What has a tile now: the streams of the members, or our own while a screen is captured.</summary>
    public ObservableCollection<ScreenStreamVM> Streams { get; } = [];

    /// <summary>Leaves our own tile alone, so that drawing the others does not disturb the measurements.</summary>
    public void ShowCapture()
    {
        ShowStreams([_own]);
        SetWatched(_own, true);
    }

    public void ShowMembers()
    {
        SetWatched(_own, false);
        ShowStreams(_streams);
    }

    /// <summary>Gives a frame to every watched stream of the members. Any thread.</summary>
    public void PushPattern(RawVideoFrame frame)
    {
        foreach (var stream in _streams)
            if (stream.IsWatched)
                stream.PushFrame(frame);
    }

    /// <summary>Gives a frame of the captured screen to our own stream. Any thread.</summary>
    public void PushCapture(RawVideoFrame frame) => _own.PushFrame(frame);

    public void ClearPictures()
    {
        foreach (var stream in Streams)
            stream.Clear();
    }

    /// <summary>Shows the issues on every watched picture. A picture that is moved forgets them, so it is told again.</summary>
    public void SetIssues(IReadOnlyList<StreamIssue> issues)
    {
        foreach (var stream in Streams)
        {
            var shown = stream.IsWatched ? issues : [];

            if (!ReferenceEquals(stream.Issues, shown))
                stream.Issues = shown;
        }
    }

    public void PushSamplePerf()
    {
        var streams = Streams.Where(stream => stream.IsWatched).Select(SamplePerf.Stream).ToList();
        PushPerf(SamplePerf.Network(), streams);
    }

    /// <summary>Leaves only what the surface measures by itself.</summary>
    public void PushEmptyPerf() => PushPerf(null, []);

    /// <summary>Lights the rings of a few who can talk.</summary>
    public void ChangeSpeakers()
    {
        var talking = Peers.Where(peer => peer is { IsMicrophoneMuted: false, IsAfk: false, IsCurrentUser: false })
            .OrderBy(_ => Random.Shared.Next()).Take(Speakers).ToHashSet();

        foreach (var peer in Peers)
            peer.IsSpeaking = talking.Contains(peer);
    }

    public void UpdateTexts()
    {
        foreach (var stream in _streams.Append(_own))
            stream.UpdateTexts();
    }

    private void PushPerf(NetworkPerf? network, IReadOnlyList<StreamPerf> streams)
    {
        var report = new MediaPerfReport("sample", TimeSpan.FromSeconds(1), network, streams,
            new Dictionary<int, AudioReceivePerf>());
        var now = _time.GetElapsedTime(_started);

        foreach (var stream in Streams)
            stream.PushPerf(report, now);
    }

    private PeerVM CreatePeer(int id, SampleMember member)
    {
        var model = new PeerModel
        {
            UserId = id,
            IsConnected = true,
            IsApproved = true,
            State = member.State,
            IsReconnecting = member.IsReconnecting,
            IsMicrophoneMuted = member.IsMicrophoneMuted,
            IsSoundMuted = member.IsSoundMuted,
            IsAfk = member.IsAfk,
            AfkReason = member.AfkReason,
            IsListening = member.Kind == UserKind.Bot,
            IsScreenShareActive = member.Stream?.Source == MediaSourceType.Screen,
            IsCameraActive = member.Stream?.Source == MediaSourceType.Camera
        };
        var user = new UserModel
        {
            Id = id,
            CoordinatorInstanceId = "sample",
            Username = member.Name,
            Kind = member.Kind,
            State = member.Account,
            Status = UserStatus.Online,
            AvatarUrl = AvatarUrl(id, member)
        };

        return new PeerVM(model, id == OwnId, _playback, _viewProfile, ToggleWatched,
            kick: _ => { }, ban: _ => { }, admit: (_, _) => { }, poke: (_, _) => { }, user)
        {
            IsInEnteredSession = true,
            RoleName = member.Role,
            IsOwner = member.IsOwner,
            IsVoiceForbidden = member.IsVoiceForbidden,
            IsMuted = member.IsMutedByUs,
            CameraWatchAction = (peer, _) => ToggleWatched(peer)
        };
    }

    private ScreenStreamVM CreateStream(int id, SampleMember member, SampleStream sample)
    {
        var stream = new ScreenStreamVM(id, id == OwnId, member.Name, _playback, SetWatched, ToggleExpanded)
        {
            SourceType = sample.Source,
            Codec = sample.Codec,
            WatchBlock = sample.Block,
            AvatarUrl = AvatarUrl(id, member),
            CanPopOut = true,
            RequestPlacement = SetPlacement
        };

        // From the end of the list, where nobody shows anything
        stream.SetViewers(SampleMembers.All
            .Select((viewer, index) => (Id: OwnId + index, Member: viewer))
            .Where(viewer => viewer.Id != id && viewer.Id != OwnId && viewer.Member.Kind == UserKind.User)
            .Reverse()
            .Take(sample.Viewers)
            .Select(viewer => new ScreenViewerItem(viewer.Id, viewer.Member.Name, AvatarUrl(viewer.Id, viewer.Member))));
        return stream;
    }

    private static string? AvatarUrl(int id, SampleMember member) => member.HasAvatar ? SampleAvatars.Url(id) : null;

    private void ShowStreams(IReadOnlyList<ScreenStreamVM> streams)
    {
        // The windows close with the placement, before their streams are gone from the surface
        foreach (var stream in Streams)
        {
            SetPlacement(stream, StreamPlacement.Tile);
            stream.Clear();
        }

        Streams.Clear();

        foreach (var stream in streams)
            Streams.Add(stream);

        UpdateCanExpand();
    }

    private void ToggleWatched(PeerVM peer)
    {
        if (Streams.FirstOrDefault(stream => stream.UserId == peer.PeerData.UserId) is not { } stream)
            return;

        if (stream.IsWatched || !stream.IsWatchBlocked)
            SetWatched(stream, !stream.IsWatched);
    }

    private void SetWatched(ScreenStreamVM stream, bool isWatched)
    {
        stream.IsWatched = isWatched;

        if (Peers.FirstOrDefault(peer => peer.PeerData.UserId == stream.UserId) is { } peer)
        {
            peer.IsWatchingScreen = isWatched && !stream.IsCamera;
            peer.IsWatchingCamera = isWatched && stream.IsCamera;
        }

        if (isWatched)
            return;

        SetPlacement(stream, StreamPlacement.Tile);

        if (stream.IsExpanded)
            ToggleExpanded(stream);

        stream.Clear();
    }

    private void ToggleExpanded(ScreenStreamVM stream)
    {
        if (stream is { IsExpanded: false, CanExpand: false })
            return;

        var isExpanded = !stream.IsExpanded;

        foreach (var other in Streams)
        {
            other.IsExpanded = isExpanded && other == stream;
            other.IsHidden = isExpanded && other != stream;
        }
    }

    private void SetPlacement(ScreenStreamVM stream, StreamPlacement placement)
    {
        if (stream.Placement == placement)
            return;

        // An expanded picture leaving its tile gives the surface back to the others
        if (placement != StreamPlacement.Tile && stream.IsExpanded)
            ToggleExpanded(stream);

        stream.Placement = placement;

        // Back on the surface, behind whatever is expanded there
        if (placement == StreamPlacement.Tile)
            stream.IsHidden = Streams.Any(other => other != stream && other.IsExpanded);

        UpdateCanExpand();
    }

    // A picture can be expanded while there's another one to hide behind it
    private void UpdateCanExpand()
    {
        var canExpand = Streams.Count(stream => stream.IsInTile) > 1;

        foreach (var stream in Streams)
        {
            if (stream.IsExpanded && (!canExpand || !stream.IsInTile))
                ToggleExpanded(stream);

            stream.CanExpand = canExpand && stream.IsInTile;
        }
    }
}
