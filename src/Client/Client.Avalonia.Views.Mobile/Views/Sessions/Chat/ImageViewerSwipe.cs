using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Client.Avalonia.Controls.Images;
using Client.Avalonia.Styles.Animation;
using Client.Mobile.Views.Common;

namespace Client.Mobile.Views.Sessions.Chat;

/// <summary>
/// The picture of the image viewer follows a finger up or down while it is not zoomed, the rest fading
/// as it goes; let go far enough or flung, it flies off and closes.
/// </summary>
internal static class ImageViewerSwipe
{
    /// <summary>
    /// Attaches the swipe to a viewer: a grid with the picture, the backdrop button and the bar.
    /// Once per viewer; the gesture is kept in its tag.
    /// </summary>
    public static void Attach(Grid viewer, Action close)
    {
        if (viewer.Tag is DragGesture || viewer.Children.OfType<ZoomableImage>().FirstOrDefault() is not { } image)
            return;

        var backdrop = viewer.Children.OfType<Button>().FirstOrDefault();
        var bar = viewer.Children.OfType<Border>().FirstOrDefault();
        var shift = new TranslateTransform();
        image.RenderTransform = shift;

        void Follow(double offset)
        {
            shift.Y = offset;
            var opacity = 1 - Math.Min(1, Math.Abs(offset) / Math.Max(1, viewer.Bounds.Height / 2));
            if (backdrop != null)
                backdrop.Opacity = opacity;
            if (bar != null)
                bar.Opacity = opacity;
        }

        void Restore()
        {
            shift.Y = 0;
            backdrop?.ClearValue(Visual.OpacityProperty);
            bar?.ClearValue(Visual.OpacityProperty);
        }

        viewer.Tag = new DragGesture(viewer, Orientation.Vertical)
        {
            // The bar has buttons of its own
            CanStart = (source, _) => bar == null || source == null || !(ReferenceEquals(source, bar) || bar.IsVisualAncestorOf(source)),
            Moved = Follow,
            Ended = async (offset, velocity) =>
            {
                var height = viewer.Bounds.Height;
                var isFlung = Math.Abs(velocity) > DragGesture.FlingVelocity && Math.Sign(velocity) == Math.Sign(offset);
                var duration = Motion.Get(MotionDuration.Short);
                if (Math.Abs(offset) > height / 5 || isFlung)
                {
                    var target = Math.Sign(offset) * height;
                    await DragGesture.Animate(viewer, duration, progress => Follow(offset + (target - offset) * progress));
                    close();
                    Restore();
                    return;
                }

                await DragGesture.Animate(viewer, duration, progress => Follow(offset * (1 - progress)));
                Restore();
            }
        };
    }
}
