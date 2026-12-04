using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Threading;
using ReactiveUI;

namespace Client.ViewModels.Main;

// TEMPORARY: notices to try the status bar with: its "…" menu, the order, the colors and the animations.
// To be removed with this file and its call in CreateStatusNotices.
public partial class MainWindowVM
{
    private static readonly Dictionary<StatusNoticeLevel, string[]> TestNoticeIcons = new()
    {
        [StatusNoticeLevel.Special] = ["DevBuildIcon"],
        [StatusNoticeLevel.Warning] =
            ["WarningIcon", "SafeModeNoticeIcon", "MediaDisabledNoticeIcon", "SoftwareRenderingNoticeIcon"],
        [StatusNoticeLevel.Info] = ["BrowserIcon", "IInCircleIcon"],
        [StatusNoticeLevel.Hint] = ["PictureInPictureIcon", "TipIcon"]
    };

    private static IEnumerable<StatusNoticeVM> CreateTestStatusNotices()
    {
        var random = Random.Shared;
        var levels = Enum.GetValues<StatusNoticeLevel>();
        var priorities = Enum.GetValues<StatusNoticePriority>();

        return Enumerable.Range(1, 20).Select(number =>
        {
            var level = levels[random.Next(levels.Length)];
            var priority = priorities[random.Next(priorities.Length)];
            var icons = TestNoticeIcons[level];
            StatusNoticeVM? notice = null;

            // A click hides the notice for two seconds: its leaving and coming back are animated
            var command = ReactiveCommand.Create(() =>
            {
                notice!.IsShown = false;
                DispatcherTimer.RunOnce(() => notice.IsShown = true, TimeSpan.FromSeconds(2));
            });

            notice = new StatusNoticeVM(level, priority, icons[random.Next(icons.Length)],
                () => $"Тест {number}", () => $"Уровень: {level}, приоритет: {priority}", command, isShown: true);
            return notice;
        }).ToList();
    }
}
