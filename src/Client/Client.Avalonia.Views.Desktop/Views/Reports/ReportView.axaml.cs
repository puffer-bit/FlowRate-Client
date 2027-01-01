using Client.ViewModels.Reports;
using Client.Views.Common;
using Client.Views.Dialogs;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace Client.Views.Reports;

internal sealed partial class ReportView : ViewControl<ReportVM>
{
    public ReportView()
    {
        InitializeComponent();
        this.WhenActivated(disposables => ViewModel!.CloseWindow.RegisterCloseHandler(this).DisposeWith(disposables));
    }
}
