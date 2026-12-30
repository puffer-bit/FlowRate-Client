using System;
using System.Collections.Generic;

namespace Client.Avalonia.Video.Preview;

/// <summary>Goes through the scenarios one after another, until it is paused on one. Has no timer: the owner ticks it.</summary>
internal sealed class ScenarioPlayer
{
    private static readonly TimeSpan ScenarioDuration = TimeSpan.FromSeconds(6);

    private readonly IReadOnlyList<IssueScenario> _scenarios;
    private DateTimeOffset _ends;

    public ScenarioPlayer(IReadOnlyList<IssueScenario> scenarios)
    {
        _scenarios = scenarios;
    }

    public int Index { get; private set; }

    public bool IsPaused { get; private set; }

    public IssueScenario Current => _scenarios[Index];

    public TimeSpan Left => _ends - DateTimeOffset.UtcNow;

    public event Action? ScenarioChanged;

    /// <summary>Shows a scenario from its start; an index past either end goes around.</summary>
    public void Show(int index)
    {
        Index = (index + _scenarios.Count) % _scenarios.Count;
        _ends = DateTimeOffset.UtcNow + ScenarioDuration;
        ScenarioChanged?.Invoke();
    }

    public void SetPaused(bool isPaused)
    {
        IsPaused = isPaused;
        _ends = DateTimeOffset.UtcNow + ScenarioDuration;
    }

    public void Tick()
    {
        if (!IsPaused && Left <= TimeSpan.Zero)
            Show(Index + 1);
    }
}
