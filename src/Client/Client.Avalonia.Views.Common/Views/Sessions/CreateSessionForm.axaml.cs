using Avalonia;
using Avalonia.Controls;

namespace Client.Views.Shared.Sessions;

/// <summary>
/// The fields of a new session, or of a private chat or group: its type, name, members and limits. The dialog or the
/// page around it is of the platform.
/// </summary>
public sealed partial class CreateSessionForm : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<CreateSessionForm, bool>(nameof(IsTouch));

    /// <summary>Whether it is on a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    /// <summary>For a host that opens the form straight into typing the name.</summary>
    public TextBox NameField => NameInput;

    /// <summary>For a host that opens the form straight into searching for members.</summary>
    public TextBox MemberSearchField => MemberSearchInput;

    public CreateSessionForm() => InitializeComponent();
}
