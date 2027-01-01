using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Client.ViewModels.Sessions.Forward;

namespace Client.Views.Shared.Sessions;

/// <summary>
/// The chats a message or shared content can go to, a quote of it and a comment to it. The dialog or the page around it,
/// with the title and the buttons, is of the platform.
/// </summary>
public sealed partial class ForwardMessageForm : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ForwardMessageForm, bool>(nameof(IsTouch));

    /// <summary>Whether it is on a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    /// <summary>For a host that opens the form straight into searching.</summary>
    public TextBox SearchField => SearchInput;

    public ForwardMessageForm()
    {
        InitializeComponent();
        SearchInput.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
    }

    // Enter takes the first chat found; with nothing typed it is left to the button of the window
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || DataContext is not ChatTargetsVM viewModel || viewModel.Search.Trim().Length == 0)
            return;
        viewModel.PickFirst();
        e.Handled = true;
    }

    private void Target_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ChatTargetsVM viewModel && (sender as Control)?.DataContext is ForwardTargetVM target)
            viewModel.Pick(target);
    }
}
