using Client.Views.Dialogs;
using Client.Views.Profile;
using Client.Views.Common;
using ReactiveUI;
using ReactiveUI.Primitives;
using Client.ViewModels.Sessions.Create;

namespace Client.Views.Sessions.Create;

internal sealed partial class CreateSessionView : ViewControl<CreateSessionWindowVM>
{
    public CreateSessionView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            ViewModel!.CloseWindow.RegisterCloseHandler(this).DisposeWith(disposables);
            if (ViewModel.AvatarPicker is { } avatarPicker)
                AvatarFilePicker.Register(avatarPicker, this).DisposeWith(disposables);

            // The dialog opens straight into typing the name
            if (ViewModel.IsPrivateMode)
            {
                Form.MemberSearchField.FocusWhenLoaded();
                _ = ViewModel.InitializeMembersAsync();
            }
            else Form.NameField.FocusWhenLoaded();
        });
    }
}
