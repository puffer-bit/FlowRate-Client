using Client.Analyzers.Streams;

namespace Client.Avalonia.Controls.Media;

internal enum StreamPerfLevel
{
    Normal,
    Secondary,
    Good,
    Warning,
    Bad
}

internal enum StreamPerfLineKind
{
    /// <summary>The main values and, in <see cref="StreamPerfLine.Value"/>, the worst trouble.</summary>
    Summary,

    /// <summary>A coloured dot and a text.</summary>
    Status,
    Header,
    Text,
    Pair,

    /// <summary>How the delay is made up of its stages.</summary>
    Delay,

    /// <summary>Opens and closes the details.</summary>
    Toggle
}

/// <summary>A line of the statistics, as built by <see cref="StreamPerfLines"/>.</summary>
/// <param name="Level">Of the value where there is one, of the label otherwise.</param>
internal sealed record StreamPerfLine(StreamPerfLineKind Kind, string Label, string? Value = null,
    StreamPerfLevel Level = StreamPerfLevel.Normal)
{
    /// <summary>Nothing is known yet: the dot is grey and pulses.</summary>
    public bool IsWaiting { get; init; }

    public StreamPerfGraph? Graph { get; init; }
    public StreamDelay? Delay { get; init; }
}

/// <param name="Top">The top of the scale while no value is above it, so that a small change looks small.</param>
/// <param name="Warning">Where a line marks the value that is worth a warning.</param>
internal sealed record StreamPerfGraph(IReadOnlyList<(TimeSpan At, double? Value)> Points, double Top, double? Warning = null);
