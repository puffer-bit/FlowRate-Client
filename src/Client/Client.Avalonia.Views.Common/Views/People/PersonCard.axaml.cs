using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Shared.People;

/// <summary>The avatar, the name and the status of a person in a list.</summary>
public sealed partial class PersonCard : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<PersonCard, bool>(nameof(IsTouch));

    public static readonly StyledProperty<bool> IsMemberProperty =
        AvaloniaProperty.Register<PersonCard, bool>(nameof(IsMember));

    /// <summary>Whether it is on a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    /// <summary>The person is listed as a member of a group.</summary>
    public bool IsMember
    {
        get => GetValue(IsMemberProperty);
        set => SetValue(IsMemberProperty, value);
    }

    public PersonCard() => InitializeComponent();
}
