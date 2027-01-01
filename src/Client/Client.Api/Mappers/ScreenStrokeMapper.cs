using Client.Core.Sessions.Hybrid;
using Shared.Models.Notifications.SessionInfo;
using Shared.Models.Requests.SessionActions.HybridSession;
using Shared.Validation;

namespace Client.Api.Mappers;

internal static class ScreenStrokeMapper
{
    public static HybridSessionDrawRequest ToRequest(this ScreenStrokePart part, int sessionId, int sharerUserId)
    {
        var points = new List<int>(part.Points.Count * Limits.StrokePointSize);
        foreach (var (x, y, time) in part.Points)
        {
            points.Add(ToCoordinate(x));
            points.Add(ToCoordinate(y));
            points.Add((int)Math.Clamp(time.TotalMilliseconds, 0, Limits.StrokeTimeMaxMs));
        }

        return new HybridSessionDrawRequest(sessionId, sharerUserId, part.StrokeId, points);
    }

    // The points come from another client through the server, which checks them, but a broken end must not throw here
    public static ScreenStrokePart ToPart(this HybridSessionDrawnNotification drawn)
    {
        var values = drawn.Points;
        var points = new List<DrawnPoint>(values.Count / Limits.StrokePointSize);

        for (var i = 0; i + Limits.StrokePointSize <= values.Count; i += Limits.StrokePointSize)
            points.Add(new DrawnPoint((double)values[i] / Limits.StrokeCoordinateMax,
                (double)values[i + 1] / Limits.StrokeCoordinateMax, TimeSpan.FromMilliseconds(values[i + 2])));

        return new ScreenStrokePart(drawn.StrokeId, points);
    }

    private static int ToCoordinate(double share) =>
        (int)Math.Round(Math.Clamp(share, 0, 1) * Limits.StrokeCoordinateMax);
}
