using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Client.Views.Shared.Chat;

/// <summary>
/// A list that belongs to a chat, such as its users or its pinned messages: the header, what is told while the
/// list loads or when it failed, and the list itself as the content. On a desktop it stands beside the chat under
/// a small caption; on a phone (<see cref="IsTouch"/>) it covers the chat as a page with a title and a back button.
/// </summary>
[TemplatePart("PART_Back", typeof(Button))]
public sealed class ChatSidePanel : ContentControl
{
    public static readonly StyledProperty<IImage?> IconProperty =
        AvaloniaProperty.Register<ChatSidePanel, IImage?>(nameof(Icon));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<ChatSidePanel, string?>(nameof(Title));

    public static readonly StyledProperty<string?> CaptionProperty =
        AvaloniaProperty.Register<ChatSidePanel, string?>(nameof(Caption));

    public static readonly StyledProperty<object?> HeaderActionProperty =
        AvaloniaProperty.Register<ChatSidePanel, object?>(nameof(HeaderAction));

    public static readonly StyledProperty<string?> LoadingTextProperty =
        AvaloniaProperty.Register<ChatSidePanel, string?>(nameof(LoadingText));

    public static readonly StyledProperty<bool> IsLoadingProperty =
        AvaloniaProperty.Register<ChatSidePanel, bool>(nameof(IsLoading));

    public static readonly StyledProperty<string?> ErrorTextProperty =
        AvaloniaProperty.Register<ChatSidePanel, string?>(nameof(ErrorText));

    public static readonly StyledProperty<bool> HasErrorProperty =
        AvaloniaProperty.Register<ChatSidePanel, bool>(nameof(HasError));

    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ChatSidePanel, bool>(nameof(IsTouch));

    private Button? _back;

    /// <summary>Before the caption on a desktop.</summary>
    public IImage? Icon
    {
        get => GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>The header on a phone; the tooltip of the caption on a desktop.</summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The header on a desktop, e.g. with the number of items.</summary>
    public string? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    /// <summary>At the right of the header, e.g. a button with the options of the list.</summary>
    public object? HeaderAction
    {
        get => GetValue(HeaderActionProperty);
        set => SetValue(HeaderActionProperty, value);
    }

    public string? LoadingText
    {
        get => GetValue(LoadingTextProperty);
        set => SetValue(LoadingTextProperty, value);
    }

    public bool IsLoading
    {
        get => GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public string? ErrorText
    {
        get => GetValue(ErrorTextProperty);
        set => SetValue(ErrorTextProperty, value);
    }

    public bool HasError
    {
        get => GetValue(HasErrorProperty);
        set => SetValue(HasErrorProperty, value);
    }

    /// <summary>Whether the panel is a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    /// <summary>Raised by the back button, which only a phone has.</summary>
    public event Action? BackRequested;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_back != null)
            _back.Click -= OnBackClick;

        _back = e.NameScope.Find<Button>("PART_Back");
        if (_back != null)
            _back.Click += OnBackClick;
    }

    private void OnBackClick(object? sender, RoutedEventArgs e) => BackRequested?.Invoke();
}
