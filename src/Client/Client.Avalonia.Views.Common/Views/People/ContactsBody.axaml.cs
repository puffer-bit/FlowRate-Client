using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Client.ViewModels.People;

namespace Client.Views.Shared.People;

/// <summary>
/// The search, the tabs and the people of the contacts. The dialog or the page around it is of the platform.
/// </summary>
public sealed partial class ContactsBody : UserControl
{
    public static readonly StyledProperty<bool> IsTouchProperty =
        AvaloniaProperty.Register<ContactsBody, bool>(nameof(IsTouch));

    /// <summary>Whether it is on a page of a phone</summary>
    public bool IsTouch
    {
        get => GetValue(IsTouchProperty);
        set => SetValue(IsTouchProperty, value);
    }

    /// <summary>For a host that opens the contacts straight into searching.</summary>
    public TextBox SearchField => SearchInput;

    public ContactsBody() => InitializeComponent();

    private void Profile_Click(object? sender, RoutedEventArgs e) => Run(sender, contacts => contacts.ViewProfileCommand);

    private void Write_Click(object? sender, RoutedEventArgs e) => Run(sender, contacts => contacts.WriteCommand);

    private void Run(object? sender, Func<ContactsVM, System.Windows.Input.ICommand> command)
    {
        if (DataContext is ContactsVM contacts && (sender as Control)?.DataContext is PersonVM person)
            command(contacts).Execute(person);
    }
}
