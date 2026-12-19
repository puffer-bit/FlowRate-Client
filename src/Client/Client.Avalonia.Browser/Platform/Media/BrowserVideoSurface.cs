using System;
using System.Runtime.InteropServices.JavaScript;
using Client.Core.Media;

namespace Client.Browser.Platform.Media;

/// <summary>
/// The video element one watched track plays in, which the browser decodes and draws itself: .NET only places it
/// over its tile, and hears its size and counters from the page.
/// </summary>
/// <remarks>The browser runs .NET on its one thread: everything here comes on it.</remarks>
internal sealed partial class BrowserVideoSurface(JSObject element) : IVideoSurface, IDisposable
{
    private (int Width, int Height)? _frameSize;
    private FrameStats? _stats;
    private bool _isDisposed;

    public (int Width, int Height)? FrameSize => _frameSize;

    public event Action? FrameSizeChanged;

    public FrameStats? Stats => _stats;

    public void Place(VideoSurfacePlacement? placement)
    {
        if (_isDisposed)
            return;

        if (placement is { } place)
            PlaceJs(element, true, place.X, place.Y, place.Width, place.Height);
        else
            PlaceJs(element, false, 0, 0, 0, 0);
    }

    /// <summary>The track plays at another size.</summary>
    public void SetFrameSize(int width, int height)
    {
        if (_frameSize == (width, height))
            return;

        _frameSize = (width, height);
        FrameSizeChanged?.Invoke();
    }

    /// <summary>The counters the page read last.</summary>
    public void SetStats(FrameStats stats) => _stats = stats;

    /// <summary>The page took the element away with its track.</summary>
    public void Dispose()
    {
        if (_isDisposed)
            return;

        _isDisposed = true;
        element.Dispose();
    }

    [JSImport("placeVideo", BrowserMediaPeer.ModuleName)]
    private static partial void PlaceJs(JSObject element, bool isShown, double x, double y, double width, double height);
}
