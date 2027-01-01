namespace Client.Core.Sessions.Hybrid;

/// <param name="X">Where in the picture, from 0 at the left edge to 1 at the right one.</param>
/// <param name="Y">From 0 at the top to 1 at the bottom.</param>
/// <param name="Time">Since the line was begun.</param>
public readonly record struct DrawnPoint(double X, double Y, TimeSpan Time);

/// <summary>
/// The next points of a line drawn on a shared screen. A line of one point is a mark. There is no last part: lines just
/// fade away.
/// </summary>
/// <param name="StrokeId">The number of the line among those of its author, the same in all its parts.</param>
public sealed record ScreenStrokePart(int StrokeId, IReadOnlyList<DrawnPoint> Points);
