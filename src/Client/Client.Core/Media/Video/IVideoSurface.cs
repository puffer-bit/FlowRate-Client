namespace Client.Core.Media;

/// <summary>
/// The picture of one watched stream that the platform decodes and draws itself, outside the renderer of the
/// window, as the canvas of a worker in the browser: no frame of it passes through .NET. A view only tells it
/// where to go and reads how it fares.
/// </summary>
public interface IVideoSurface
{
    /// <summary>The size of the frames, null before the first one. Any thread.</summary>
    (int Width, int Height)? FrameSize { get; }

    /// <summary>Raised when <see cref="FrameSize"/> changes, on any thread.</summary>
    event Action? FrameSizeChanged;

    /// <summary>The counters of the frames since the picture started, or null before the first one. Any thread.</summary>
    FrameStats? Stats { get; }

    /// <summary>
    /// Puts the picture where a view shows it, or hides it with null. Called on the UI thread, by one view at a
    /// time.
    /// </summary>
    void Place(VideoSurfacePlacement? placement);
}

/// <summary>
/// Where a picture goes, in device-independent pixels from the top left corner of the window: the frame
/// already fitted into its view.
/// </summary>
public readonly record struct VideoSurfacePlacement(double X, double Y, double Width, double Height);
