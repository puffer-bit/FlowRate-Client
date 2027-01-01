using System;
using System.Collections.ObjectModel;
using System.Linq;
using Client.Core.Sessions.Hybrid;
using Client.Core.Users;
using Client.ViewModels.Sessions.List;
using ReactiveUI;
using Shared.Enums;
using Shared.Enums.User;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Made-up members of a session in the view models of the client. UI thread.</summary>
internal sealed class SampleMembers
{
    private const int OwnId = 1;
    // With both viewers who draw
    private const int StartCount = 8;
    private const int MaxSpeakers = 2;

    private static readonly Sample[] All =
    [
        new("You"),
        new("Aurora"),
        new("Максим") { IsMicrophoneMuted = true },
        new("The One With A Really Long Nickname") { HasAvatar = false },
        new("Лиса"),
        new("Echo") { IsMicrophoneMuted = true, IsSoundMuted = true },
        new("Фёдор") { IsAfk = true },
        new("PixelFox") { IsSharing = true },
        new("Катя") { HasAvatar = false },
        new("Nightowl"),
        new("Dmitry") { IsMicrophoneMuted = true },
        new("Полина")
    ];

    private readonly SamplePlayback _playback = new();
    private readonly ReactiveCommand<int, ReactiveUI.Primitives.RxVoid> _viewProfile = ReactiveCommand.Create<int>(_ => { });

    private readonly SampleDrawing _drawing;

    public SampleMembers(SampleDrawing drawing)
    {
        _drawing = drawing;
        _drawing.AllowedChanged += ShowDrawing;
        for (var i = 0; i < StartCount; i++)
            Join();
    }

    public ObservableCollection<PeerVM> Peers { get; } = [];

    public void Join()
    {
        if (Peers.Count < All.Length)
            Peers.Add(Create(OwnId + Peers.Count, All[Peers.Count]));
    }

    public void Leave()
    {
        // We stay
        if (Peers.Count > 1)
            Peers.RemoveAt(Peers.Count - 1);
    }

    /// <summary>We are out of the call and see nobody in it.</summary>
    public void LeaveCall() => Peers.Clear();

    /// <summary>Lights the rings of a few who can talk, or of nobody.</summary>
    public void ChangeSpeakers()
    {
        var talking = Peers.Where(peer => peer is { IsMicrophoneMuted: false, IsAfk: false })
            .OrderBy(_ => Random.Shared.Next()).Take(Random.Shared.Next(MaxSpeakers + 1)).ToHashSet();

        foreach (var peer in Peers)
            peer.IsSpeaking = talking.Contains(peer);
    }

    private void ShowDrawing()
    {
        foreach (var peer in Peers)
            ShowDrawing(peer);
    }

    private void ShowDrawing(PeerVM peer)
    {
        peer.CanForbidDrawing = _drawing.IsAllowed;
        peer.IsDrawingForbidden = _drawing.IsForbidden(peer.PeerData.UserId);
    }

    private PeerVM Create(int id, Sample sample)
    {
        var model = new PeerModel
        {
            UserId = id,
            IsConnected = true,
            IsApproved = true,
            State = HybridSessionPeerState.Connected,
            IsMicrophoneMuted = sample.IsMicrophoneMuted,
            IsSoundMuted = sample.IsSoundMuted,
            IsAfk = sample.IsAfk,
            IsScreenShareActive = sample.IsSharing
        };
        var user = new UserModel
        {
            Id = id,
            CoordinatorInstanceId = "sample",
            Username = sample.Name,
            Kind = UserKind.User,
            State = UserState.Normal,
            Status = UserStatus.Online,
            AvatarUrl = sample.HasAvatar ? SampleAvatars.Url(id) : null
        };

        var peer = new PeerVM(model, id == OwnId, _playback, _viewProfile, _ => { },
            kick: _ => { }, ban: _ => { }, admit: (_, _) => { }, poke: (_, _) => { }, user)
        {
            IsInEnteredSession = true,
            ForbidDrawingAction = (viewer, isForbidden) => _drawing.Forbid(viewer.PeerData.UserId, isForbidden)
        };
        // Forbidden stays forbidden for who leaves and comes back
        ShowDrawing(peer);
        return peer;
    }

    private sealed record Sample(string Name)
    {
        public bool HasAvatar { get; init; } = true;
        public bool IsMicrophoneMuted { get; init; }
        public bool IsSoundMuted { get; init; }
        public bool IsAfk { get; init; }
        public bool IsSharing { get; init; }
    }
}
