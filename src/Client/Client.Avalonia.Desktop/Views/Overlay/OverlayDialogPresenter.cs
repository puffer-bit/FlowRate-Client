using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Client.Views.Dialogs;
using Client.Views.Shared.Dialogs;

namespace Client.Views.Overlay;

/// <summary>
/// Shows the dialogs of the client as they are, and those asked for in the clickable overlay at its size: they lie in a
/// layer of the window that the scale of its content does not reach.
/// </summary>
internal sealed class OverlayDialogPresenter : IDialogPresenter
{
    private readonly WindowDialogPresenter _presenter = new();

    public bool CanShow(Visual? owner) => _presenter.CanShow(owner);

    public Task<TResult> ShowAsync<TResult>(Control content, Visual? owner, TResult dismissedResult, bool fillWindow = false)
    {
        if (owner == null || TopLevel.GetTopLevel(owner) is not InteractiveOverlayWindow { Scale: var scale })
            return _presenter.ShowAsync(content, owner, dismissedResult, fillWindow);

        var scaled = new ScaledContent { Scale = scale, Child = content };
        // The dialog takes its width from the largest one of a form, while a message is as wide as its text
        if (content is not MessageBoxView)
            scaled.MaxWidth = content.MaxWidth * scale;
        if (fillWindow)
            scaled.MaxHeight = content.MaxHeight * scale;

        return _presenter.ShowAsync(scaled, owner, dismissedResult, fillWindow);
    }

    public void Close(Visual content, object? result = null) => _presenter.Close(content, result);
}
