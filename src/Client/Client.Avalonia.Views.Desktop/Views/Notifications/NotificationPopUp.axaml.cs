using Client.ViewModels.Notifications;
using Client.Views.Common;

namespace Client.Views.Notifications;

public sealed partial class NotificationPopUp : ViewControl<NotificationPopUpVM>
{
    public NotificationPopUp()
    {
        InitializeComponent();
    }
}
