using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Client.ViewModels.Main;

namespace Client.Views.Main;

/// <summary>
/// The strip under the content of the main window: the special notices on the left, the tasks in progress, the
/// ping and the notification center on the right.
/// </summary>
internal sealed partial class MainStatusBar : UserControl
{
    private MainWindowVM? _notices;

    public MainStatusBar()
    {
        InitializeComponent();

        // The menu of the "…" button lists the notices the row had no room for, as it is now
        var flyout = (Flyout)MoreButton.Flyout!;
        flyout.Opening += (_, _) =>
        {
            if (flyout.Content is ItemsControl list)
                list.ItemsSource = Notices.Overflowed.Select(child => child.DataContext)
                    .OfType<StatusNoticeVM>().Where(notice => notice.IsShown).ToList();
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not MainWindowVM vm || ReferenceEquals(vm, _notices))
            return;

        _notices = vm;

        // One button per notice, in the order of the view model, before the "…" button. Each sits in a
        // reveal that folds it in and out as it is shown and hidden
        while (Notices.Children.Count > 1)
            Notices.Children.RemoveAt(0);

        var index = 0;
        foreach (var notice in vm.StatusNotices)
        {
            var button = new Button();
            button.Theme = (ControlTheme)Resources["NoticeButton"]!;
            button.Classes.Set("special", notice.IsSpecial);
            button.Classes.Set("release", notice.IsRelease);
            // A passive notice only shows its icon and title: no hover, no tooltip, no click, no focus
            if (notice.IsPassive)
            {
                button.IsHitTestVisible = false;
                button.Focusable = false;
            }

            if (notice.OffersFullApp)
                button.Click += (_, _) => ShowFullAppCard(notice, button);

            var reveal = new WidthReveal { DataContext = notice, Child = button, IsRevealed = notice.IsShown };
            // Held as long as the bar, as the notices are
            notice.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(StatusNoticeVM.IsShown))
                    reveal.IsRevealed = notice.IsShown;
            };
            Notices.Children.Insert(index++, reveal);
        }
    }

    // From the menu of the "…" button: the menu closes, the card opens over the button in its place
    private void OnOverflowedNoticeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: StatusNoticeVM { OffersFullApp: true } notice })
            Dispatcher.UIThread.Post(() => ShowFullAppCard(notice, MoreButton));
    }

    private void ShowFullAppCard(StatusNoticeVM notice, Control target)
    {
        var card = (Flyout)Resources["FullAppCard"]!;
        ((Control)card.Content!).DataContext = notice;
        card.ShowAt(target);
    }

    private void OnDownloadApp(object? sender, RoutedEventArgs e)
    {
        ((Flyout)Resources["FullAppCard"]!).Hide();
        DownloadAppLink.Open(this);
    }
}
