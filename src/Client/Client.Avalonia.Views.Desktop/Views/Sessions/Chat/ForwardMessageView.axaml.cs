using Client.ViewModels.Sessions.Forward;
using Client.Views.Common;
using Client.Views.Dialogs;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace Client.Views.Sessions.Chat;

internal sealed partial class ForwardMessageView : ViewControl<ForwardMessageVM>
{
    public ForwardMessageView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            ViewModel!.CloseWindow.RegisterCloseHandler(this).DisposeWith(disposables);
            Form.SearchField.FocusWhenLoaded();
        });
    }
}
