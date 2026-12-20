using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Client.Application.Ports;
using Client.Core.Media;
using ReactiveUI;

using RxVoid = ReactiveUI.Primitives.RxVoid;

namespace Client.ViewModels.Sessions.Hybrid;

/// <summary>
/// The windows and the monitors of the share dialog, where the application lists them itself, and the one chosen.
/// </summary>
public sealed class ScreenSourcesVM : ReactiveObject
{
    // Enough for the 18-point icon of a row on a screen of twice the density
    private const int AppIconPixels = 36;

    private readonly IScreenSourceProvider _provider;

    // What the running share shows, offered again
    private readonly VideoInput? _sharedInput;

    // The icons of the applications, one per process, for as long as the dialog lives
    private readonly Dictionary<uint, Task<Bitmap?>> _appIcons = new();

    private bool _isRefreshing;

    public ObservableCollection<ScreenSourceItemVM> Windows { get; } = new();

    public ScreenSourceItemVM? SelectedWindow
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    public ObservableCollection<ScreenSourceItemVM> Monitors { get; } = new();

    public ScreenSourceItemVM? SelectedMonitor
    {
        get;
        set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>
    /// Monitors are being chosen from rather than windows.
    /// </summary>
    public bool IsMonitorsMode
    {
        get;
        set
        {
            this.RaiseAndSetIfChanged(ref field, value);
            this.RaisePropertyChanged(nameof(IsWindowsMode));
        }
    }

    public bool IsWindowsMode => !IsMonitorsMode;

    /// <summary>
    /// The system does not let the application capture the screen, so the lists stay empty.
    /// </summary>
    public bool IsScreenAccessDenied
    {
        get;
        private set => this.RaiseAndSetIfChanged(ref field, value);
    }

    /// <summary>The chosen window or monitor as something to capture; null while none is chosen.</summary>
    public VideoInput? SelectedInput => IsMonitorsMode
        ? SelectedMonitor == null ? null : new MonitorVideoInput(SelectedMonitor.Source.Handle)
        : SelectedWindow == null ? null : new WindowVideoInput(SelectedWindow.Source.Handle);

    public ReactiveCommand<RxVoid, RxVoid> SelectWindowsCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> SelectMonitorsCommand { get; }

    /// <param name="sharedInput">What the running share shows, when the dialog changes it.</param>
    public ScreenSourcesVM(IScreenSourceProvider provider, VideoInput? sharedInput)
    {
        _provider = provider;
        _sharedInput = sharedInput;

        SelectWindowsCommand = ReactiveCommand.Create(() => { IsMonitorsMode = false; });
        SelectMonitorsCommand = ReactiveCommand.Create(() => { IsMonitorsMode = true; });
    }

    public void Load()
    {
        IsScreenAccessDenied = !_provider.RequestAccess();

        Merge(Windows, _provider.GetWindows(), loadIcons: true);
        Merge(Monitors, _provider.GetMonitors(), loadIcons: false);

        // The running share is offered again
        switch (_sharedInput)
        {
            case MonitorVideoInput monitor:
                SelectedMonitor = Monitors.FirstOrDefault(item => item.Source.Handle == monitor.Handle);
                IsMonitorsMode = true;
                break;
            case WindowVideoInput window:
                SelectedWindow = Windows.FirstOrDefault(item => item.Source.Handle == window.Handle);
                IsMonitorsMode = false;
                break;
        }
    }

    /// <summary>
    /// Lists the windows and the monitors again, off the UI thread: windows come and go, and change their titles.
    /// The rows that stay keep their place and the choice.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_isRefreshing || IsScreenAccessDenied)
            return;

        _isRefreshing = true;
        try
        {
            var provider = _provider;
            var (windows, monitors) = await Task.Run(() => (provider.GetWindows(), provider.GetMonitors()));
            Merge(Windows, windows, loadIcons: true);
            Merge(Monitors, monitors, loadIcons: false);
        }
        catch (Exception)
        {
            // The list stays as it was, the next round tries again
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    /// <summary>
    /// Brings the rows to the sources: removes those that are gone, takes the new titles, and adds the
    /// new sources in the order the system gives them. A chosen source that is gone is chosen no more.
    /// </summary>
    private void Merge(ObservableCollection<ScreenSourceItemVM> items, IReadOnlyList<ScreenSource> sources, bool loadIcons)
    {
        var byHandle = new Dictionary<IntPtr, ScreenSource>();
        foreach (var source in sources)
            byHandle.TryAdd(source.Handle, source);

        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (!byHandle.TryGetValue(item.Source.Handle, out var source))
            {
                if (item == SelectedWindow)
                    SelectedWindow = null;
                if (item == SelectedMonitor)
                    SelectedMonitor = null;
                items.RemoveAt(i);
            }
            else if (item.Source != source)
                item.Source = source;
        }

        var known = items.Select(item => item.Source.Handle).ToHashSet();
        var index = 0;
        foreach (var source in byHandle.Values)
        {
            if (known.Contains(source.Handle))
            {
                index = items.IndexOf(items.First(item => item.Source.Handle == source.Handle)) + 1;
                continue;
            }

            var item = new ScreenSourceItemVM(source);
            items.Insert(Math.Min(index, items.Count), item);
            index++;
            if (loadIcons)
                _ = LoadIconAsync(item);
        }
    }

    private async Task LoadIconAsync(ScreenSourceItemVM item)
    {
        var processId = item.Source.ProcessId;
        if (processId == 0)
            return;

        if (!_appIcons.TryGetValue(processId, out var icon))
        {
            var provider = _provider;
            icon = Task.Run(() => DecodeIcon(provider.GetAppIcon(processId)));
            _appIcons[processId] = icon;
        }

        item.Icon = await icon;
    }

    private static Bitmap? DecodeIcon(byte[]? png)
    {
        if (png == null)
            return null;

        try
        {
            using var stream = new MemoryStream(png);
            return Bitmap.DecodeToWidth(stream, AppIconPixels);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
