using System;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Client.ViewModels.People;
using Client.ViewModels.Sessions.Create;

namespace Client.Views.Shared.Sessions;

/// <summary>
/// The steps of a new chat, group or channel, and of editing a group. The dialog or the page around it, with the title
/// and the buttons, is of the platform.
/// </summary>
public sealed partial class CreateSessionForm : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<CreateSessionForm, bool>(nameof(IsTouch));

    private CreateSessionWindowVM? _viewModel;

    /// <summary>Whether it is on a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    public CreateSessionForm()
    {
        InitializeComponent();
        SearchInput.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as CreateSessionWindowVM);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Attach(null);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (this.IsAttachedToVisualTree())
            Attach(DataContext as CreateSessionWindowVM);
    }

    private void Attach(CreateSessionWindowVM? viewModel)
    {
        if (_viewModel == viewModel)
            return;
        if (_viewModel != null)
            _viewModel.PropertyChanged -= OnViewModelChanged;

        _viewModel = viewModel;
        if (viewModel == null)
            return;

        viewModel.PropertyChanged += OnViewModelChanged;
        FocusField();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CreateSessionWindowVM.Step))
            FocusField();
    }

    /// <summary>Puts the cursor into the field of the step; a phone would open its keyboard over the list.</summary>
    private void FocusField()
    {
        if (IsTouch)
            return;

        // The step shows after its bindings
        Dispatcher.UIThread.Post(() =>
        {
            var field = _viewModel switch
            {
                null => null,
                { IsGroupStep: true } => GroupNameInput,
                { IsChannelStep: true } => ChannelNameInput,
                _ => SearchInput
            };
            field?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is not { } viewModel || e.Key != Key.Enter)
            return;

        if (viewModel.SearchQuery.Trim().Length > 0)
            UiTask.Run(viewModel.PickFirstAsync);
        else if (((ICommand)viewModel.SubmitCommand).CanExecute(null))
            ((ICommand)viewModel.SubmitCommand).Execute(null);
        e.Handled = true;
    }

    private void Person_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } viewModel || (sender as Control)?.DataContext is not PersonVM person)
            return;

        if (((ICommand)viewModel.PickCommand).CanExecute(person))
            ((ICommand)viewModel.PickCommand).Execute(person);
    }

    private void MakeOwner_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PersonVM person)
            _viewModel?.MakeOwner(person);
    }
}
