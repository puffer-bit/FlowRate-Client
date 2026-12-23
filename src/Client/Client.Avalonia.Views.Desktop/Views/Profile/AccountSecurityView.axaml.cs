using Client.Views.Dialogs;
using Client.Views.Common;
using ReactiveUI;
using ReactiveUI.Primitives;
using Client.ViewModels.Profile;

namespace Client.Views.Profile;

internal sealed partial class AccountSecurityView : ViewControl<AccountSecurityVM>
{
    public AccountSecurityView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            ViewModel!.TogglePhraseVisibility = true;
            ViewModel!.CloseWindow.RegisterCloseHandler(this).DisposeWith(disposables);
        });
    }
}
