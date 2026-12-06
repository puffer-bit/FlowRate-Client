using Client.Application.Attenuation;
using Client.Application.Ports;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Client.Application.Tests;

public sealed class SystemAudioAttenuatorTests : IDisposable
{
    private sealed class Mixer : IAppAudioMixer
    {
        public Dictionary<string, (string Name, double Volume)> Streams { get; } = new();
        public int Sets { get; private set; }

        public IReadOnlyList<AppAudioStream> GetStreams() =>
            Streams.Select(pair => new AppAudioStream(pair.Key, pair.Value.Name, pair.Value.Volume)).ToList();

        public double? GetVolume(string streamId) => Streams.TryGetValue(streamId, out var stream) ? stream.Volume : null;

        public bool SetVolume(string streamId, double volume)
        {
            if (!Streams.TryGetValue(streamId, out var stream))
                return false;

            Sets++;
            // A platform rounds what it is given
            Streams[streamId] = (stream.Name, Math.Round(volume, 3));
            return true;
        }

        public void Move(string streamId, double volume) => Streams[streamId] = (Streams[streamId].Name, volume);

        public void Dispose() { }
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "attenuation-" + Guid.NewGuid().ToString("N"));
    private readonly Mixer _mixer = new();
    private readonly HiddenVideoPausesTests.ManualTime _time = new();
    private readonly AttenuationJournal _journal;

    public SystemAudioAttenuatorTests()
    {
        _journal = new AttenuationJournal(Path.Combine(_directory, "journal.txt"));
        _mixer.Streams["music"] = ("spotify", 0.8);
        _mixer.Streams["game"] = ("game.exe", 1.0);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private SystemAudioAttenuator Create(IAppAudioMixer? mixer = null) =>
        new(mixer ?? _mixer, _journal, NullLogger<SystemAudioAttenuator>.Instance, _time);

    private double Volume(string id) => _mixer.Streams[id].Volume;

    [Fact]
    public void LowersEveryStreamAndGivesTheVolumesBack()
    {
        var attenuator = Create();

        attenuator.Apply(0.5);
        Assert.Equal(0.4, Volume("music"), 3);
        Assert.Equal(0.5, Volume("game"), 3);

        attenuator.Apply(1);
        Assert.Equal(0.8, Volume("music"), 3);
        Assert.Equal(1.0, Volume("game"), 3);
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void RampsFromTheOriginalNotFromTheLastStep()
    {
        var attenuator = Create();

        attenuator.Apply(0.8);
        attenuator.Apply(0.5);
        attenuator.Apply(0.7);

        Assert.Equal(0.56, Volume("music"), 3);
    }

    [Fact]
    public void AVolumeMovedInTheMixerIsLeftAlone()
    {
        var attenuator = Create();
        attenuator.Apply(0.5);

        _mixer.Move("music", 0.9);
        attenuator.Apply(0.3);
        Assert.Equal(0.9, Volume("music"), 3);

        attenuator.Apply(1);
        Assert.Equal(0.9, Volume("music"), 3);
        Assert.Equal(1.0, Volume("game"), 3);
    }

    [Fact]
    public void AVolumeMovedJustBeforeTheReturnIsLeftAlone()
    {
        var attenuator = Create();
        attenuator.Apply(0.5);

        _mixer.Move("music", 0.2);
        attenuator.Apply(1);

        Assert.Equal(0.2, Volume("music"), 3);
    }

    [Fact]
    public void ExcludedApplicationsAreNotTouched()
    {
        var attenuator = Create();
        attenuator.SetExcludedApps(["GAME"]);

        attenuator.Apply(0.5);

        Assert.Equal(1.0, Volume("game"), 3);
        Assert.Equal(0.4, Volume("music"), 3);
    }

    [Fact]
    public void ExcludingALoweredApplicationGivesItsVolumeBack()
    {
        var attenuator = Create();
        attenuator.Apply(0.5);

        attenuator.SetExcludedApps(["spotify"]);
        attenuator.Apply(0.5);

        Assert.Equal(0.8, Volume("music"), 3);
        Assert.Equal(0.5, Volume("game"), 3);
    }

    [Fact]
    public void AStreamThatStartsWhileLoweredIsCaughtAtTheNextListing()
    {
        var attenuator = Create();
        attenuator.Apply(0.5);

        _mixer.Streams["browser"] = ("firefox", 0.6);
        attenuator.Apply(0.5);
        Assert.Equal(0.6, Volume("browser"), 3);

        _time.Advance(SystemAudioAttenuator.RefreshInterval);
        attenuator.Apply(0.5);
        Assert.Equal(0.3, Volume("browser"), 3);

        attenuator.Apply(1);
        Assert.Equal(0.6, Volume("browser"), 3);
    }

    [Fact]
    public void AStreamThatEndsIsForgotten()
    {
        var attenuator = Create();
        attenuator.Apply(0.5);

        _mixer.Streams.Remove("game");
        attenuator.Apply(0.4);
        attenuator.Apply(1);

        Assert.Equal(0.8, Volume("music"), 3);
        Assert.DoesNotContain(_journal.Load(), entry => entry.StreamId == "game");
    }

    [Fact]
    public void TheJournalIsWrittenBeforeTheVolumeChanges()
    {
        var attenuator = Create();

        attenuator.Apply(0.5);

        var entries = _journal.Load().ToDictionary(entry => entry.StreamId);
        Assert.Equal(0.8, entries["music"].Original, 6);
        Assert.Equal(0.4, entries["music"].Floor, 6);
        Assert.Equal("spotify", entries["music"].ProcessName);
    }

    [Fact]
    public void ACrashIsRecoveredAtTheNextStart()
    {
        Create().Apply(0.5);
        // The application died: nothing gave the volumes back

        Create().Recover();

        Assert.Equal(0.8, Volume("music"), 3);
        Assert.Equal(1.0, Volume("game"), 3);
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void RecoveryLeavesAVolumeTheUserChangedAfterTheCrash()
    {
        Create().Apply(0.5);
        _mixer.Move("music", 0.1);

        Create().Recover();

        Assert.Equal(0.1, Volume("music"), 3);
        Assert.Equal(1.0, Volume("game"), 3);
    }

    [Fact]
    public void RecoveryFindsARestartedApplicationByItsProcess()
    {
        Create().Apply(0.5);
        var lowered = Volume("music");
        _mixer.Streams.Remove("music");
        _mixer.Streams["music-2"] = ("spotify", lowered);

        Create().Recover();

        Assert.Equal(0.8, Volume("music-2"), 3);
    }

    [Fact]
    public void RecoveryWaitsForAnApplicationThatDoesNotPlay()
    {
        Create().Apply(0.5);
        var lowered = Volume("music");
        _mixer.Streams.Remove("music");

        var attenuator = Create();
        attenuator.Recover();
        Assert.Contains(_journal.Load(), entry => entry.StreamId == "music");

        _mixer.Streams["music"] = ("spotify", lowered);
        attenuator.Apply(0.9);

        // Given back first, then lowered from the volume of the user
        Assert.Equal(0.72, Volume("music"), 3);
    }

    [Fact]
    public void DisposeGivesTheVolumesBack()
    {
        var attenuator = Create();
        attenuator.Apply(0.5);

        attenuator.Dispose();

        Assert.Equal(0.8, Volume("music"), 3);
        Assert.Empty(_journal.Load());
    }

    [Fact]
    public void WithoutAMixerNothingHappens()
    {
        var attenuator = new SystemAudioAttenuator(null, _journal, NullLogger<SystemAudioAttenuator>.Instance, _time);

        attenuator.Apply(0.5);
        attenuator.Recover();

        Assert.False(attenuator.IsSupported);
        Assert.Equal(0, _mixer.Sets);
    }

    [Fact]
    public void JournalKeepsNamesWithTabsReadable()
    {
        _journal.Save([new AttenuationJournal.Entry("a\tb", "x\ny", 0.5, 0.25)]);

        var entry = Assert.Single(_journal.Load());
        Assert.Equal("a b", entry.StreamId);
        Assert.Equal("x y", entry.ProcessName);
        Assert.Equal(0.25, entry.Floor);
    }
}
