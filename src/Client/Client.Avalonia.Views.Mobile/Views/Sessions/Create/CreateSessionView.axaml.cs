using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.Sessions.Create;

namespace Client.Mobile.Views.Sessions.Create;

/// <summary>
/// The steps that create a chat, a group or a channel, on the whole screen.
/// </summary>
public sealed partial class CreateSessionView : UserControl
{
    public CreateSessionView()
    {
        InitializeComponent();
    }

    /// <summary>To the step before, or out of the form from the first one; the server is waited for.</summary>
    public void GoBack()
    {
        if (DataContext is not CreateSessionWindowVM { IsBusy: false } viewModel)
            return;

        ICommand command = viewModel.CanGoBack ? viewModel.BackCommand : viewModel.CloseCommand;
        command.Execute(null);
    }

    private void OnBackClick(object? sender, RoutedEventArgs e) => GoBack();
}
