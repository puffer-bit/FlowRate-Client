using System;
using Client.Avalonia.Localization;

namespace Client.ViewModels.Sessions.Chat;

public sealed class ChatDateSeparatorVM : IMessageListItemVM
{
    public string DateText { get; set; }
    
    public ChatDateSeparatorVM(DateTimeOffset dateTime)
    {
        var localDate = dateTime.ToLocalTime().Date;
        var today = DateTime.Today;

        if (localDate == today)
        {
            DateText = Strings.Get("date.today");
        }
        else if (localDate == today.AddDays(-1))
        {
            DateText = Strings.Get("date.yesterday");
        }
        else
        {
            DateText = Strings.FormatLongDate(localDate);
        }
    }

}