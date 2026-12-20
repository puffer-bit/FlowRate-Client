using Client.Application.Attenuation;
using Client.Application.Sessions.Hybrid;
using Client.Core.Settings;
using Xunit;

namespace Client.Application.Tests;

public sealed class AttenuationControllerTests : IDisposable
{
    private const int Session = 7;
    private const int Me = 1;
    private const int Other = 2;

    private readonly HiddenVideoPausesTests.ManualTime _time = new();
    private readonly VoiceActivityService _voiceActivity = new();
    private readonly AttenuationController _controller;
    private readonly List<(AttenuationTarget Target, double Factor)> _changes = [];

    public AttenuationControllerTests()
    {
        _controller = new AttenuationController(_voiceActivity, _time);
        _controller.SetCurrentUser(Me);
        _controller.FactorChanged += (target, factor) => _changes.Add((target, factor));
    }

    public void Dispose() => _controller.Dispose();

    // The timer of the controller is re-armed on every step: the clock goes forward one step at a time
    private void Run(TimeSpan duration)
    {
        for (var passed = TimeSpan.Zero; passed < duration; passed += AttenuationController.Step)
            _time.Advance(AttenuationController.Step);
    }

    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan HoldAndRelease =
        AttenuationController.Hold + AttenuationController.Release + TimeSpan.FromMilliseconds(100);

    private double Media => _controller.GetFactor(AttenuationTarget.Media);

    [Fact]
    public void ByDefaultOnlyMediaGetsQuieterWhileOthersSpeak()
    {
        _voiceActivity.Set(Session, Other, true);
        Run(Settle);

        Assert.Equal(1 - AttenuationSettings.DefaultAmount, Media, 6);
        Assert.Equal(1, _controller.GetFactor(AttenuationTarget.UiSounds));
        Assert.Equal(1, _controller.GetFactor(AttenuationTarget.System));
    }

    [Fact]
    public void ByDefaultOurOwnSpeechChangesNothing()
    {
        _voiceActivity.Set(Session, Me, true);
        Run(Settle);

        Assert.Equal(1, Media);
        Assert.Empty(_changes);
    }

    [Fact]
    public void EachSideUsesItsOwnAmountAndTheDeepestWins()
    {
        _controller.Apply(new AttenuationSettings
        {
            Media = new AttenuationGroup
            {
                WhenISpeak = true, WhenISpeakAmount = 0.8, WhenOthersSpeak = true, WhenOthersSpeakAmount = 0.3
            }
        });

        _voiceActivity.Set(Session, Other, true);
        Run(Settle);
        Assert.Equal(0.7, Media, 6);

        _voiceActivity.Set(Session, Me, true);
        Run(Settle);
        Assert.Equal(0.2, Media, 6);

        _voiceActivity.Set(Session, Me, false);
        Run(HoldAndRelease);
        Assert.Equal(0.7, Media, 6);
    }

    [Fact]
    public void EachGroupReactsOnlyToItsOwnSides()
    {
        _controller.Apply(new AttenuationSettings
        {
            Media = new AttenuationGroup(),
            UiSounds = new AttenuationGroup { WhenISpeak = true, WhenISpeakAmount = 0.4 },
            System = new AttenuationGroup { WhenOthersSpeak = true, WhenOthersSpeakAmount = 0.9 }
        });

        _voiceActivity.Set(Session, Me, true);
        Run(Settle);
        Assert.Equal(1, Media);
        Assert.Equal(0.6, _controller.GetFactor(AttenuationTarget.UiSounds), 6);
        Assert.Equal(1, _controller.GetFactor(AttenuationTarget.System));

        _voiceActivity.Set(Session, Me, false);
        _voiceActivity.Set(Session, Other, true);
        Run(HoldAndRelease);
        Assert.Equal(1, Media);
        Assert.Equal(1, _controller.GetFactor(AttenuationTarget.UiSounds));
        Assert.Equal(0.1, _controller.GetFactor(AttenuationTarget.System), 6);
    }

    [Fact]
    public void PauseShorterThanHoldKeepsTheSoundsQuieter()
    {
        _voiceActivity.Set(Session, Other, true);
        Run(Settle);
        _voiceActivity.Set(Session, Other, false);
        Run(AttenuationController.Hold - TimeSpan.FromMilliseconds(100));

        Assert.Equal(0.5, Media, 6);

        _voiceActivity.Set(Session, Other, true);
        Run(AttenuationController.Hold);

        Assert.Equal(0.5, Media, 6);
    }

    [Fact]
    public void VolumeComesBackSmoothlyAfterTheHold()
    {
        _voiceActivity.Set(Session, Other, true);
        Run(Settle);
        _voiceActivity.Set(Session, Other, false);
        Run(AttenuationController.Hold + TimeSpan.FromMilliseconds(100));

        Assert.InRange(Media, 0.5 + 1e-6, 1 - 1e-6);

        _changes.Clear();
        Run(HoldAndRelease);

        Assert.Equal(1, Media);
        Assert.True(_changes.Count > 1);
        Assert.Equal(_changes.Select(change => change.Factor).Order(), _changes.Select(change => change.Factor));
    }

    [Fact]
    public void SeveralSpeakersKeepTheSoundsQuieterUntilTheLastStops()
    {
        _voiceActivity.Set(Session, Other, true);
        _voiceActivity.Set(Session, 3, true);
        Run(Settle);

        _voiceActivity.Set(Session, Other, false);
        Run(HoldAndRelease);
        Assert.Equal(0.5, Media, 6);

        _voiceActivity.Set(Session, 3, false);
        Run(HoldAndRelease);
        Assert.Equal(1, Media);
    }

    [Fact]
    public void TurningTheGroupOffBringsTheVolumeBack()
    {
        _voiceActivity.Set(Session, Other, true);
        Run(Settle);

        _controller.Apply(new AttenuationSettings { Media = new AttenuationGroup() });
        Run(AttenuationController.Release);

        Assert.Equal(1, Media);
    }

    [Fact]
    public void LeavingTheSessionBringsTheVolumeBack()
    {
        _voiceActivity.Set(Session, Other, true);
        Run(Settle);

        _voiceActivity.Clear(Session);
        Run(HoldAndRelease);

        Assert.Equal(1, Media);
    }

    [Fact]
    public void WithoutACurrentUserEveryVoiceIsSomeoneElse()
    {
        _controller.SetCurrentUser(null);

        _voiceActivity.Set(Session, Me, true);
        Run(Settle);

        Assert.Equal(0.5, Media, 6);
    }

    [Fact]
    public void AfterDisposeSpeechChangesNothing()
    {
        _controller.Dispose();

        _voiceActivity.Set(Session, Other, true);
        Run(Settle);

        Assert.Equal(1, Media);
    }
}
