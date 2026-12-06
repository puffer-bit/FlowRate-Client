using Client.Application.Attenuation;
using Client.Application.Coordinator.Users;
using Client.Core.Settings;
using Client.Core.Users;
using Xunit;

namespace Client.Application.Tests;

public class AttenuatedPeerPlaybackTests
{
    private sealed class Playback : IPeerPlaybackService
    {
        private readonly Dictionary<(int, PeerAudioChannel), PeerPlayback> _values = new();
        public event Action<int, PeerAudioChannel, PeerPlayback>? Changed;
        public Task LoadAsync(string coordinatorInstanceId, IReadOnlyCollection<int> userIds) => Task.CompletedTask;
        public PeerPlayback Get(int userId, PeerAudioChannel channel) =>
            _values.GetValueOrDefault((userId, channel), PeerPlayback.Default);

        public void Set(int userId, PeerAudioChannel channel, PeerPlayback playback)
        {
            _values[(userId, channel)] = playback;
            Changed?.Invoke(userId, channel, playback);
        }
    }

    private sealed class Controller : IAttenuationController
    {
        public double Media { get; set; } = 1;
        public event Action<AttenuationTarget, double>? FactorChanged;
        public double GetFactor(AttenuationTarget target) => target == AttenuationTarget.Media ? Media : 1;
        public void Apply(AttenuationSettings settings) { }
        public void SetCurrentUser(int? userId) { }

        public void Change(double media)
        {
            Media = media;
            FactorChanged?.Invoke(AttenuationTarget.Media, media);
        }
    }

    [Theory]
    [InlineData(0.6, false, 0.5, 0.3)]
    [InlineData(1.0, false, 0.25, 0.25)]
    // +18 dB at the end of the overdrive, halved: still above the normal range
    [InlineData(2.0, true, 0.5, 4.0)]
    [InlineData(1.5, true, 0.1, 0.2828427)]
    public void ScaledEffectiveVolumeIsTheOriginalTimesTheFactor(double volume, bool overdrive, double factor,
        double expected)
    {
        var scaled = AttenuatedPeerPlayback.Scale(new PeerPlayback(volume, false, overdrive), factor);

        Assert.Equal(expected, scaled.EffectiveVolume, 5);
    }

    [Fact]
    public void MutedStaysMuted()
    {
        Assert.Equal(0, AttenuatedPeerPlayback.Scale(new PeerPlayback(1, true, false), 0.5).EffectiveVolume);
    }

    [Fact]
    public void OnlyTheScreenSoundIsScaledAndTheStoredValuesStay()
    {
        var inner = new Playback();
        var controller = new Controller { Media = 0.5 };
        using var attenuated = new AttenuatedPeerPlayback(inner, controller);
        inner.Set(3, PeerAudioChannel.Screen, new PeerPlayback(0.8, false, false));

        Assert.Equal(0.4, attenuated.Get(3, PeerAudioChannel.Screen).EffectiveVolume, 6);
        Assert.Equal(1, attenuated.Get(3, PeerAudioChannel.Voice).EffectiveVolume);
        Assert.Equal(0.8, inner.Get(3, PeerAudioChannel.Screen).Volume);
    }

    [Fact]
    public void AFactorChangeReachesTheSessionsForEveryScreenHeard()
    {
        var inner = new Playback();
        var controller = new Controller();
        using var attenuated = new AttenuatedPeerPlayback(inner, controller);
        List<(int User, PeerAudioChannel Channel, double Volume)> heard = [];
        attenuated.Changed += (user, channel, playback) => heard.Add((user, channel, playback.EffectiveVolume));
        attenuated.Get(3, PeerAudioChannel.Screen);
        attenuated.Get(4, PeerAudioChannel.Voice);

        controller.Change(0.25);

        var change = Assert.Single(heard);
        Assert.Equal((3, PeerAudioChannel.Screen), (change.User, change.Channel));
        Assert.Equal(0.25, change.Volume, 6);
    }
}
