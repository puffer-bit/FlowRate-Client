using System;
using Client.Core.Settings;

namespace Client.Services;

/// <summary>
/// How the status bar looks, as the appearance settings say; applied by <see cref="AppearanceApplier"/>.
/// </summary>
public static class StatusBarAppearance
{
    /// <summary>How the special notices at the left of the bar are shown.</summary>
    public static StatusNoticeStyle NoticeStyle { get; private set; } = StatusNoticeStyle.IconAndLabel;

    public static event Action? Changed;

    public static void Apply(StatusNoticeStyle noticeStyle)
    {
        if (NoticeStyle == noticeStyle)
            return;

        NoticeStyle = noticeStyle;
        Changed?.Invoke();
    }
}
