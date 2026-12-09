using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Client.Avalonia.Styles.Animation;
using Client.Tools.Logging;
using Client.Views.Dialogs;
using Client.ViewModels.Sessions.Hybrid;
using ReactiveUI;
using Serilog.Events;

namespace Client.Views.Sessions.Hybrid;

/// <summary>One event of the journal as a row shows it.</summary>
internal sealed record LogRow(LogEntry Entry)
{
    public string Time => Entry.Timestamp.ToString("HH:mm:ss.fff");

    public string Level => Entry.Level switch
    {
        LogEventLevel.Verbose => "VRB",
        LogEventLevel.Debug => "DBG",
        LogEventLevel.Information => "INF",
        LogEventLevel.Warning => "WRN",
        LogEventLevel.Error => "ERR",
        _ => "FTL"
    };

    public bool IsWarning => Entry.Level == LogEventLevel.Warning;
    public bool IsError => Entry.Level >= LogEventLevel.Error;
    public bool HasException => Entry.Exception != null;

    public bool Contains(string text) =>
        Entry.Message.Contains(text, StringComparison.OrdinalIgnoreCase)
        || Entry.Category?.Contains(text, StringComparison.OrdinalIgnoreCase) == true
        || Entry.Exception?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>A bounded, live view of events explicitly attributed to one session, shown as a dialog.</summary>
internal sealed partial class HybridSessionLogsView : UserControl
{
    private const int WarningsFilter = 1;
    private const int ErrorsFilter = 2;

    // Everything of the session that the journal still keeps, and the part of it the filters let through
    private readonly List<LogRow> _all = [];
    private readonly ObservableCollection<LogRow> _shownRows = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private IDisposable? _shown;
    private ScrollViewer? _scroll;
    private readonly int _sessionId;
    private long _sequence;

    // Deleted from this view by the user, and not shown again until the application exits. The journal itself
    // keeps them: it is the one of the whole application
    private static readonly HashSet<long> Deleted = [];

    // The newest events stay in view until the user scrolls up from them
    private bool _follow = true;

    /// <summary>Shows the journal of <paramref name="session"/> over the window that hosts <paramref name="owner"/>.</summary>
    public static void Open(Visual owner, HybridSessionStatusBarVM session)
    {
        if (InWindowDialog.CanShow(owner))
            _ = InWindowDialog.ShowAsync<object?>(new HybridSessionLogsView(session), owner, null, fillWindow: true);
    }

    private HybridSessionLogsView(HybridSessionStatusBarVM session)
    {
        InitializeComponent();
        _sessionId = session.SessionId;
        Header.Subtitle = session.SessionName;
        Header.CloseCommand = ReactiveCommand.Create(() => InWindowDialog.Close(this));
        Journal.ItemsSource = _shownRows;

        Search.TextChanged += (_, _) => Filter();
        Levels.SelectionChanged += (_, _) => Filter();
        Latest.Click += (_, _) => Follow();
        Copy.Click += (_, _) => _ = CopyAsync();
        Clear.Click += (_, _) => DeleteAll();
        Journal.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);

        _timer.Tick += (_, _) => Refresh();
        // Reads the log only while the dialog is shown: not while its window is minimized
        Loaded += (_, _) => _shown = ShownState.Watch(this, isShown =>
        {
            if (!isShown)
            {
                _timer.Stop();
                return;
            }

            Refresh();
            _timer.Start();
        });
        Unloaded += (_, _) =>
        {
            _shown?.Dispose();
            _shown = null;
            _timer.Stop();
        };
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // The scroll of a stack trace is not the one of the journal
        if (e.Source is not ScrollViewer scroll || scroll.TemplatedParent != Journal)
            return;

        _scroll = scroll;
        if (scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 4)
            _follow = true;
        else if (e.OffsetDelta.Y < 0)
            _follow = false;
        Latest.IsVisible = !_follow;
    }

    private void Follow()
    {
        _follow = true;
        Latest.IsVisible = false;
        _scroll?.ScrollToEnd();
        if (_shownRows.Count > 0)
            Journal.ScrollIntoView(_shownRows.Count - 1);
    }

    private bool Matches(LogRow row)
    {
        var level = Levels.SelectedIndex switch
        {
            WarningsFilter => row.IsWarning,
            ErrorsFilter => row.IsError,
            _ => true
        };
        var text = Search.Text?.Trim();
        return level && (string.IsNullOrEmpty(text) || row.Contains(text));
    }

    private void Filter()
    {
        _shownRows.Clear();
        foreach (var row in _all.Where(Matches))
            _shownRows.Add(row);
        UpdateCounts();
        Follow();
    }

    private void Refresh()
    {
        var snapshot = ClientLogging.Memory.Snapshot();
        // A clear removes retained history too, even if the next event is for another session.
        var oldest = snapshot.Count == 0 ? long.MaxValue : snapshot[0].Sequence;
        _all.RemoveAll(row => row.Entry.Sequence < oldest);
        while (_shownRows.Count > 0 && _shownRows[0].Entry.Sequence < oldest)
            _shownRows.RemoveAt(0);

        var added = false;
        foreach (var entry in snapshot.Where(entry => entry.Sequence > _sequence && entry.SessionId == _sessionId
                                                     && !Deleted.Contains(entry.Sequence)))
        {
            var row = new LogRow(entry);
            _all.Add(row);
            if (!Matches(row))
                continue;
            _shownRows.Add(row);
            added = true;
        }
        if (snapshot.Count > 0)
            _sequence = snapshot[^1].Sequence;

        UpdateCounts();
        if (added && _follow)
            Follow();
    }

    private void UpdateCounts()
    {
        AllCount.Text = _all.Count.ToString();
        WarningCount.Text = _all.Count(row => row.IsWarning).ToString();
        ErrorCount.Text = _all.Count(row => row.IsError).ToString();
        Shown.Text = $"{_shownRows.Count} / {_all.Count}";
        NoEvents.IsVisible = _all.Count == 0;
        NoMatches.IsVisible = _all.Count != 0 && _shownRows.Count == 0;
        Copy.IsEnabled = _shownRows.Count != 0;
        Clear.IsEnabled = _all.Count != 0;
    }

    private static string Format(IEnumerable<LogRow> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows)
        {
            text.AppendLine($"{row.Time}  {row.Level}  {row.Entry.ShortCategory}  {row.Entry.Message}");
            if (row.Entry.Exception != null)
                text.AppendLine(row.Entry.Exception);
        }
        return text.ToString();
    }

    private void OnCopyRow(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LogRow row } && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            _ = clipboard.SetTextAsync(Format([row]).TrimEnd());
    }

    private void OnDeleteRow(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: LogRow row })
            return;

        // After the menu has closed: removing the row takes away what it is attached to
        Dispatcher.UIThread.Post(() =>
        {
            Deleted.Add(row.Entry.Sequence);
            _all.Remove(row);
            _shownRows.Remove(row);
            UpdateCounts();
        });
    }

    // Every event of the session, also the ones the filters keep out of view
    private void DeleteAll()
    {
        Deleted.UnionWith(_all.Select(row => row.Entry.Sequence));
        _all.Clear();
        _shownRows.Clear();
        UpdateCounts();
        _follow = true;
        Latest.IsVisible = false;
    }

    // What the filters let through, as plain text
    private async Task CopyAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;

        await clipboard.SetTextAsync(Format(_shownRows));

        CopyImage.Bind(Image.SourceProperty, new DynamicResourceExtension("MarkIcon"));
        await Task.Delay(TimeSpan.FromSeconds(1.5));
        CopyImage.Bind(Image.SourceProperty, new DynamicResourceExtension("CopyIcon"));
    }
}
