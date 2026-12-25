using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Client.Avalonia.Controls.Menus;

/// <summary>Shows the menus of <see cref="AppMenu"/> the way the platform shows its own.</summary>
public interface IMenuPresenter
{
    /// <param name="target">What the menu acts on.</param>
    /// <param name="content">The items; they have the data context of the target.</param>
    /// <param name="request">What asked for a context menu, or null when a button was clicked.</param>
    void Show(Control target, Control content, ContextRequestedEventArgs? request);
}

/// <summary>
/// The menus of a view that the desktop and the phone share: <c>ClickTemplate</c> opens with a click on a button,
/// <c>ContextTemplate</c> with a right click, or a press and hold, on any control. They are shown by
/// <see cref="Presenter"/>, or in a flyout when the platform has none. The items are built from the template when
/// the menu opens, so a row of a list costs nothing for its menu.
/// </summary>
public static class AppMenu
{
    public static readonly AttachedProperty<IDataTemplate?> ClickTemplateProperty =
        AvaloniaProperty.RegisterAttached<Button, IDataTemplate?>("ClickTemplate", typeof(AppMenu));

    public static readonly AttachedProperty<IDataTemplate?> ContextTemplateProperty =
        AvaloniaProperty.RegisterAttached<Control, IDataTemplate?>("ContextTemplate", typeof(AppMenu));

    /// <summary>Set by the root view of a phone; the desktop hosts leave it null.</summary>
    public static IMenuPresenter? Presenter { get; set; }

    static AppMenu()
    {
        ClickTemplateProperty.Changed.AddClassHandler<Button>((button, e) =>
        {
            button.Click -= OnButtonClick;
            if (e.NewValue != null)
                button.Click += OnButtonClick;
        });

        ContextTemplateProperty.Changed.AddClassHandler<Control>((control, e) =>
        {
            control.RemoveHandler(Control.ContextRequestedEvent, OnContextRequested);
            if (e.NewValue != null)
                control.AddHandler(Control.ContextRequestedEvent, OnContextRequested);
        });
    }

    public static IDataTemplate? GetClickTemplate(Button button) => button.GetValue(ClickTemplateProperty);
    public static void SetClickTemplate(Button button, IDataTemplate? value) => button.SetValue(ClickTemplateProperty, value);

    public static IDataTemplate? GetContextTemplate(Control control) => control.GetValue(ContextTemplateProperty);
    public static void SetContextTemplate(Control control, IDataTemplate? value) => control.SetValue(ContextTemplateProperty, value);

    private static void OnButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            Show(button, GetClickTemplate(button), null);
    }

    private static void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (!e.Handled && sender is Control control)
            e.Handled = Show(control, GetContextTemplate(control), e);
    }

    /// <returns>False when the template gave nothing to show.</returns>
    private static bool Show(Control target, IDataTemplate? template, ContextRequestedEventArgs? request)
    {
        var data = target.DataContext;
        if (template?.Build(data) is not { } content)
            return false;

        content.DataContext = data;
        if (Presenter is { } presenter)
        {
            presenter.Show(target, content, request);
            return true;
        }

        // At the pointer that asked for it; next to the control when a button or the keyboard did
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, Content = content };
        flyout.ShowAt(target, request?.TryGetPosition(null, out _) == true);
        return true;
    }
}
