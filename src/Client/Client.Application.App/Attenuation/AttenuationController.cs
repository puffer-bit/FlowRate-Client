using Client.Application.Sessions.Hybrid;
using Client.Core.Settings;

namespace Client.Application.Attenuation;

public sealed class AttenuationController : IAttenuationController, IDisposable
{
    /// <summary>The time to go from the full volume to silence; smaller amounts take a part of it.</summary>
    public static readonly TimeSpan Attack = TimeSpan.FromMilliseconds(100);

    /// <summary>How long the sounds stay quieter after the speech ends, so that pauses between words do not pump.</summary>
    public static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(450);

    /// <summary>The time to go from silence back to the full volume.</summary>
    public static readonly TimeSpan Release = TimeSpan.FromMilliseconds(400);

    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(20);

    private static readonly AttenuationTarget[] Targets = Enum.GetValues<AttenuationTarget>();

    private readonly IVoiceActivityService _voiceActivity;
    private readonly TimeProvider _time;
    private readonly ITimer _timer;

    private readonly Lock _lock = new();
    private readonly HashSet<(int SessionId, int UserId)> _speaking = [];
    private readonly double[] _factors = [1, 1, 1];
    private AttenuationSettings _settings = new();
    private int? _currentUser;
    private Speech _me;
    private Speech _others;
    private long _lastTick;
    private bool _isTicking;
    private bool _isDisposed;

    public event Action<AttenuationTarget, double>? FactorChanged;

    public AttenuationController(IVoiceActivityService voiceActivity, TimeProvider? time = null)
    {
        _voiceActivity = voiceActivity;
        _time = time ?? TimeProvider.System;
        _timer = _time.CreateTimer(_ => Tick(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _voiceActivity.Changed += OnSpeakingChanged;
    }

    public double GetFactor(AttenuationTarget target)
    {
        lock (_lock)
            return _factors[(int)target];
    }

    public void Apply(AttenuationSettings settings)
    {
        // A copy: the settings page keeps changing its own instance
        var copy = new AttenuationSettings
        {
            Media = Copy(settings.Media),
            UiSounds = Copy(settings.UiSounds),
            System = Copy(settings.System),
            ExcludedApps = settings.ExcludedApps.ToArray()
        };

        lock (_lock)
        {
            _settings = copy;
            StartTicking();
        }
    }

    public void SetCurrentUser(int? userId)
    {
        lock (_lock)
        {
            _currentUser = userId;
            UpdateSpeech();
        }
    }

    private void OnSpeakingChanged(int sessionId, int userId, bool isSpeaking)
    {
        lock (_lock)
        {
            if (isSpeaking)
                _speaking.Add((sessionId, userId));
            else
                _speaking.Remove((sessionId, userId));

            UpdateSpeech();
        }
    }

    /// <summary>Called under <see cref="_lock"/>.</summary>
    private void UpdateSpeech()
    {
        var now = _time.GetTimestamp();
        var meSpeaks = _currentUser is { } me && _speaking.Any(item => item.UserId == me);
        // Before we know who we are, every voice is someone else's
        var othersSpeak = _speaking.Any(item => item.UserId != _currentUser);

        _me = _me.Update(meSpeaks, now);
        _others = _others.Update(othersSpeak, now);
        StartTicking();
    }

    /// <summary>Called under <see cref="_lock"/>.</summary>
    private void StartTicking()
    {
        if (_isTicking || _isDisposed)
            return;

        _isTicking = true;
        _lastTick = _time.GetTimestamp();
        _timer.Change(Step, Timeout.InfiniteTimeSpan);
    }

    private void Tick()
    {
        List<(AttenuationTarget Target, double Factor)> changes = [];

        lock (_lock)
        {
            if (_isDisposed)
                return;

            var now = _time.GetTimestamp();
            var elapsed = _time.GetElapsedTime(_lastTick, now);
            _lastTick = now;
            var isSettled = true;

            foreach (var target in Targets)
            {
                var current = _factors[(int)target];
                var goal = Goal(Group(target), now);
                var next = goal < current
                    ? Math.Max(goal, current - elapsed / Attack)
                    : Math.Min(goal, current + elapsed / Release);

                if (next != current)
                {
                    _factors[(int)target] = next;
                    changes.Add((target, next));
                }

                if (next != goal)
                    isSettled = false;
            }

            // A hold that has not run out yet will raise the goal later
            if (_me.IsHolding(now, _time) || _others.IsHolding(now, _time))
                isSettled = false;

            if (isSettled)
                _isTicking = false;
            else
                _timer.Change(Step, Timeout.InfiniteTimeSpan);
        }

        foreach (var (target, factor) in changes)
            FactorChanged?.Invoke(target, factor);
    }

    /// <summary>The factor a group heads to now: the deepest of the cuts that apply. Called under <see cref="_lock"/>.</summary>
    private double Goal(AttenuationGroup group, long now)
    {
        var goal = 1.0;

        if (group.WhenISpeak && _me.IsActive(now, _time))
            goal = Math.Min(goal, 1 - group.WhenISpeakAmount);

        if (group.WhenOthersSpeak && _others.IsActive(now, _time))
            goal = Math.Min(goal, 1 - group.WhenOthersSpeakAmount);

        return Math.Clamp(goal, 0, 1);
    }

    private AttenuationGroup Group(AttenuationTarget target) => target switch
    {
        AttenuationTarget.Media => _settings.Media,
        AttenuationTarget.UiSounds => _settings.UiSounds,
        _ => _settings.System
    };

    private static AttenuationGroup Copy(AttenuationGroup group) => new()
    {
        WhenISpeak = group.WhenISpeak,
        WhenISpeakAmount = group.WhenISpeakAmount,
        WhenOthersSpeak = group.WhenOthersSpeak,
        WhenOthersSpeakAmount = group.WhenOthersSpeakAmount
    };

    public void Dispose()
    {
        lock (_lock)
        {
            if (_isDisposed)
                return;

            _isDisposed = true;
        }

        _voiceActivity.Changed -= OnSpeakingChanged;
        _timer.Dispose();
    }

    /// <summary>Whether someone of a side speaks, or when they stopped.</summary>
    private readonly record struct Speech(bool IsSpeaking, long? StoppedAt)
    {
        public Speech Update(bool isSpeaking, long now) =>
            isSpeaking ? new Speech(true, null)
            : IsSpeaking ? new Speech(false, now)
            : this;

        public bool IsActive(long now, TimeProvider time) => IsSpeaking || IsHolding(now, time);

        public bool IsHolding(long now, TimeProvider time) =>
            !IsSpeaking && StoppedAt is { } stoppedAt && time.GetElapsedTime(stoppedAt, now) < Hold;
    }
}
