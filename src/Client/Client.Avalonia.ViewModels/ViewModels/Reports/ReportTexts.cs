using System;
using Client.Avalonia.Localization;
using Shared.Enums;

namespace Client.ViewModels.Reports;

internal static class ReportTexts
{
    public static string Of(ReportReason reason) => Strings.Get(reason switch
    {
        ReportReason.Spam => "report.reason.spam",
        ReportReason.Abuse => "report.reason.abuse",
        ReportReason.Violence => "report.reason.violence",
        ReportReason.SexualContent => "report.reason.sexual",
        ReportReason.ChildHarm => "report.reason.childHarm",
        _ => "report.reason.other"
    });

    public static string Time(DateTimeOffset time)
    {
        var local = time.ToLocalTime();
        var days = (DateTimeOffset.Now.Date - local.Date).Days;
        return days switch
        {
            0 => Strings.Format("report.time.today", ("time", local.ToString("HH:mm"))),
            1 => Strings.Format("report.time.yesterday", ("time", local.ToString("HH:mm"))),
            _ => Strings.FormatDateTime(local)
        };
    }
}
