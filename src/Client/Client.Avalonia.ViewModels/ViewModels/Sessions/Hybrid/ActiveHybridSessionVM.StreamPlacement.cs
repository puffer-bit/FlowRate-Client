using System.Linq;

namespace Client.ViewModels.Sessions.Hybrid;

public partial class ActiveHybridSessionVM
{
    // The stream that went into picture in picture on its own when the session was left, and comes back with it
    private ScreenStreamVM? _autoPictureInPicture;

    /// <summary>
    /// The watched stream goes into picture in picture when the page of the session is left for another one,
    /// and back onto its tile when the page is shown again.
    /// </summary>
    public bool IsAutoPictureInPictureEnabled { get; set; }

    /// <summary>The page of the session is shown in the main window, or another page is. UI thread.</summary>
    public void SetPageShown(bool isShown)
    {
        if (IsClosed)
            return;

        if (isShown)
        {
            // Unless the user moved it meanwhile
            if (_autoPictureInPicture is { IsInPictureInPicture: true } returning && ScreenStreams.Contains(returning))
                SetPlacement(returning, StreamPlacement.Tile);

            _autoPictureInPicture = null;
            return;
        }

        if (!IsAutoPictureInPictureEnabled || !Client.Core.ApplicationRuntime.SupportsStreamWindows)
            return;

        var candidates = ScreenStreams.Where(stream => stream is { IsWatched: true, IsLeaving: false }).ToList();

        // A stream in a window of its own is seen anyway
        if (candidates.Count == 0 || candidates.Any(stream => !stream.IsInTile))
            return;

        // The expanded one is the one being looked at; else the first screen of someone else, else anything
        var target = candidates.FirstOrDefault(stream => stream.IsExpanded)
                     ?? candidates.FirstOrDefault(stream => stream is { IsSelf: false, IsCamera: false })
                     ?? candidates.FirstOrDefault(stream => !stream.IsSelf)
                     ?? candidates[0];

        SetPlacement(target, StreamPlacement.PictureInPicture);
        _autoPictureInPicture = target;
    }

    // From the buttons of a tile or of a window
    private void OnPlacementRequested(ScreenStreamVM stream, StreamPlacement placement)
    {
        if (IsClosed || !ScreenStreams.Contains(stream) || stream.IsLeaving)
            return;

        // Moved by hand, it is no longer brought back with the page
        if (ReferenceEquals(_autoPictureInPicture, stream))
            _autoPictureInPicture = null;

        SetPlacement(stream, placement);
    }

    private void SetPlacement(ScreenStreamVM stream, StreamPlacement placement)
    {
        if (stream.Placement == placement)
            return;

        if (placement != StreamPlacement.Tile && !stream.CanPopOut)
            return;

        // An expanded picture that leaves its tile gives the surface back to the others
        if (placement != StreamPlacement.Tile && stream.IsExpanded)
            ToggleExpanded(stream);

        stream.Placement = placement;

        // Back on the surface behind the screen expanded there
        if (placement == StreamPlacement.Tile)
            stream.IsHidden = ScreenStreams.Any(other => other != stream && other.IsExpanded);

        UpdateCanExpand();
    }
}
