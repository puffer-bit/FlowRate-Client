using Client.Application.Coordinator.Users;
using Client.Core.Users;

namespace Client.Application.Attenuation;

/// <summary>
/// The playback settings as the hybrid sessions of the application hear them: the sound of a shown screen is made
/// quieter by the media factor while someone speaks. Voices pass unchanged. The settings pages keep using the
/// service it wraps, so their sliders never move with the factor and nothing of it is stored.
/// </summary>
public sealed class AttenuatedPeerPlayback : IPeerPlaybackService, IDisposable
{
    private readonly IPeerPlaybackService _inner;
    private readonly IAttenuationController _attenuation;

    private readonly Lock _lock = new();
    // Users whose screen sound was asked for: the ones to update when the factor changes
    private readonly HashSet<int> _screenUsers = [];

    public event Action<int, PeerAudioChannel, PeerPlayback>? Changed;

    public AttenuatedPeerPlayback(IPeerPlaybackService inner, IAttenuationController attenuation)
    {
        _inner = inner;
        _attenuation = attenuation;
        _inner.Changed += OnInnerChanged;
        _attenuation.FactorChanged += OnFactorChanged;
    }

    public Task LoadAsync(string coordinatorInstanceId, IReadOnlyCollection<int> userIds) =>
        _inner.LoadAsync(coordinatorInstanceId, userIds);

    public PeerPlayback Get(int userId, PeerAudioChannel channel)
    {
        var playback = _inner.Get(userId, channel);
        if (channel != PeerAudioChannel.Screen)
            return playback;

        lock (_lock)
            _screenUsers.Add(userId);

        return Scale(playback, _attenuation.GetFactor(AttenuationTarget.Media));
    }

    public void Set(int userId, PeerAudioChannel channel, PeerPlayback playback) =>
        _inner.Set(userId, channel, playback);

    private void OnInnerChanged(int userId, PeerAudioChannel channel, PeerPlayback playback)
    {
        if (channel == PeerAudioChannel.Screen)
        {
            lock (_lock)
                _screenUsers.Add(userId);

            playback = Scale(playback, _attenuation.GetFactor(AttenuationTarget.Media));
        }

        Changed?.Invoke(userId, channel, playback);
    }

    private void OnFactorChanged(AttenuationTarget target, double factor)
    {
        if (target != AttenuationTarget.Media)
            return;

        int[] users;
        lock (_lock)
            users = _screenUsers.ToArray();

        foreach (var userId in users)
            Changed?.Invoke(userId, PeerAudioChannel.Screen, Scale(_inner.Get(userId, PeerAudioChannel.Screen), factor));
    }

    /// <summary>
    /// The settings whose <see cref="PeerPlayback.EffectiveVolume"/> is the original one times the factor. Above
    /// the normal range the slider is exponential, so a gain still above 1 is turned back into its position.
    /// </summary>
    public static PeerPlayback Scale(PeerPlayback playback, double factor)
    {
        if (factor >= 1 || playback.IsMuted)
            return playback;

        var gain = playback.EffectiveVolume * Math.Max(factor, 0);
        if (gain <= PeerPlayback.NormalMaxVolume)
            return playback with { Volume = gain };

        var position = PeerPlayback.NormalMaxVolume + Math.Log(gain) / Math.Log(PeerPlayback.OverdriveMaxGain)
            * (PeerPlayback.OverdriveMaxVolume - PeerPlayback.NormalMaxVolume);

        return playback with { Volume = position };
    }

    public void Dispose()
    {
        _inner.Changed -= OnInnerChanged;
        _attenuation.FactorChanged -= OnFactorChanged;
    }
}
