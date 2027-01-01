using Client.ViewModels.People;
using Client.Views.Common;
using Client.Views.Dialogs;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace Client.Views.People;

internal sealed partial class ContactsView : ViewControl<ContactsVM>
{
    public ContactsView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            ViewModel!.CloseWindow.RegisterCloseHandler(this).DisposeWith(disposables);
            Body.SearchField.FocusWhenLoaded();
        });
    }
}
