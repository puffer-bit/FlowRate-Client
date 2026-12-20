using Avalonia.Media.Imaging;
using Client.Core.Media;
using ReactiveUI;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// A window or a monitor in the list of the share dialog. The row outlives the source it was made
/// from: a window keeps its row, and stays chosen, while its title changes.
/// </summary>
public sealed class ScreenSourceItemVM(ScreenSource source) : ReactiveObject
{
    public ScreenSource Source
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(Title));
        }
    } = source;

    public string Title => Source.Title;

    /// <summary>The icon of the application that owns the window; null until it is loaded, or where there is none.</summary>
    public Bitmap? Icon
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(HasIcon));
        }
    }

    public bool HasIcon => Icon != null;
}
