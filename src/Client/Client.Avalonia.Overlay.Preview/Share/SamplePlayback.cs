using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Client.Application.Coordinator.Users;
using Client.Core.Users;

namespace Client.Avalonia.Overlay.Preview;

/// <summary>Keeps the volumes for the run only; there is no sound to apply them to.</summary>
internal sealed class SamplePlayback : IPeerPlaybackService
{
    private readonly Dictionary<(int UserId, PeerAudioChannel Channel), PeerPlayback> _settings = [];

    public event Action<int, PeerAudioChannel, PeerPlayback>? Changed;

    public Task LoadAsync(string coordinatorInstanceId, IReadOnlyCollection<int> userIds) => Task.CompletedTask;

    public PeerPlayback Get(int userId, PeerAudioChannel channel) =>
        _settings.GetValueOrDefault((userId, channel), PeerPlayback.Default);

    public void Set(int userId, PeerAudioChannel channel, PeerPlayback playback)
    {
        _settings[(userId, channel)] = playback;
        Changed?.Invoke(userId, channel, playback);
    }
}
