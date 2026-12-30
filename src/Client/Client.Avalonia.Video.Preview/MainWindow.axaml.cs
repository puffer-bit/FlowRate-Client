using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Client.Analyzers.Streams;
using Client.Avalonia.Localization;
using Client.Core.Media;
using Client.Core.Settings;
using Client.Core.Settings.Themes;
using Microsoft.Extensions.Logging;

namespace Client.Avalonia.Video.Preview;

/// <summary>
/// The tiles, the stream windows and the member rows of the client over a made-up session, fed by test scenarios or
/// by an interactive PipeWire capture.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int CaptureFramerateLimit = 144;
    private static readonly TimeSpan PerfInterval = TimeSpan.FromSeconds(1);

    private readonly ConsoleLogger _logger = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ScenarioPlayer _scenarios = new(IssueScenarios.All);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly PipeWireSession _pipeWire;
    private readonly SampleRoom _room = new();
    private readonly SampleStreamWindows _windows;

    private PatternFeed? _pattern;
    private DateTimeOffset _perfSampled;
    private bool _isReady;
    private bool _isClosed;
    private WindowState _stateBeforeFullScreen = WindowState.Normal;

    public MainWindow()
    {
        InitializeComponent();

        _pipeWire = new PipeWireSession(_room.PushCapture, _logger);
        _pipeWire.RatesChanged += rates => ShowStatus(
            $"Source: {rates.Source:0.0} FPS\nCapture: {rates.Delivered:0.0} FPS\n" +
            $"Display limit: {CaptureFramerateLimit} FPS\n\n{rates.Caps}");
        _pipeWire.Ended += ShowScenarios;

        _windows = new SampleStreamWindows(this);
        MemberList.ItemsSource = _room.Peers;
        MembersTitle.Text = $"In the session: {_room.Peers.Count}, streaming: {_room.Streams.Count}";

        CapturePanel.IsVisible = OperatingSystem.IsLinux();
        LanguageBox.ItemsSource = Strings.Languages;
        LanguageBox.SelectedItem = Strings.Current;
        ScenarioList.ItemsSource = IssueScenarios.All;

        _scenarios.ScenarioChanged += OnScenarioChanged;
        _timer.Tick += (_, _) => Tick();
        Opened += async (_, _) => await StartAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        _lifetime.Cancel();
        _timer.Stop();
        _windows.Dispose();
        _pipeWire.Dispose();
        _pattern?.Dispose();
        base.OnClosed(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // Only the tiles are left in fullscreen
        if (change.Property == WindowStateProperty)
            MembersPanel.IsVisible = LabPanel.IsVisible = WindowState != WindowState.FullScreen;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || (e.Key != Key.F11 && (e.Key != Key.Escape || WindowState != WindowState.FullScreen)))
            return;

        ToggleFullScreen();
        e.Handled = true;
    }

    private void OnFullScreenClick(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _stateBeforeFullScreen;
            return;
        }

        _stateBeforeFullScreen = WindowState;
        WindowState = WindowState.FullScreen;
    }

    private async Task StartAsync()
    {
        try
        {
            // The surface picks its presenter from the probe, so it is created once the probe is done
            await VideoSurfaceProbe.RunAsync(this, _logger);

            if (_isClosed)
                return;

            DebugSettings.Apply(DebugSettings.Current with
            {
                MediaPerfOverlay = MediaPerfOverlayMode.AllStreams
            });
            _isReady = true;
            Tiles.ItemsSource = _room.Streams;
            ShowScenarios();
            CaptureButton.IsEnabled = true;
            _timer.Start();
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Video preview initialization failed");
            ShowStatus(exception.Message);
        }
    }

    private void Tick()
    {
        // The scenarios are hidden while a source is picked or captured
        if (ScenarioPanel.IsVisible)
        {
            _scenarios.Tick();
            CountdownText.Text = _scenarios.IsPaused ? "Paused" : $"{Math.Max(0, _scenarios.Left.TotalSeconds):0.0} s";
        }

        if (DateTimeOffset.UtcNow - _perfSampled >= PerfInterval)
        {
            _perfSampled = DateTimeOffset.UtcNow;
            _room.ChangeSpeakers();

            if (ScenarioPanel.IsVisible)
                _room.PushSamplePerf();
            else if (_pipeWire.IsCapturing)
                _room.PushEmptyPerf();
        }

        // After the statistics: the analyzer of a stream puts its own findings in place of the scenario's
        _room.SetIssues(ScenarioPanel.IsVisible ? _scenarios.Current.Issues : []);
    }

    /// <summary>Goes back to the test picture.</summary>
    /// <param name="message">Why the capture is over, when it was not the user who stopped it.</param>
    private void ShowScenarios(string? message = null)
    {
        if (_isClosed || !_isReady)
            return;

        _room.ShowMembers();
        _windows.Track(_room.Streams);
        _pattern ??= new PatternFeed(_room.PushPattern, IssueScenarios.NormalFramerate);
        CaptureButton.Content = "Start PipeWire";
        CaptureOptions.IsEnabled = true;
        ScenarioPanel.IsVisible = true;
        ShowStatus(message);
        _scenarios.Show(_scenarios.Index);
    }

    private void HideScenarios()
    {
        ScenarioPanel.IsVisible = false;
        CaptureOptions.IsEnabled = false;
        _room.SetIssues([]);
    }

    private void OnScenarioChanged()
    {
        var scenario = _scenarios.Current;

        ScenarioList.SelectedIndex = _scenarios.Index;
        ScenarioList.ScrollIntoView(_scenarios.Index);
        IssuesText.Text = scenario.Issues.Count == 0
            ? "No badges"
            : string.Join("\n", scenario.Issues.Select(Describe));
        _room.SetIssues(scenario.Issues);

        if (_pattern != null)
            _pattern.Framerate = scenario.Framerate;

        if (scenario.ClearsPicture)
            _room.ClearPictures();
    }

    private static string Describe(StreamIssue issue)
    {
        var value = issue.Total > 0 ? $": {issue.Value} of {issue.Total}"
            : issue.Value > 0 ? $": {issue.Value}"
            : "";
        return $"{issue.Area}, {issue.Severity}: {issue.Kind}{value}";
    }

    private void OnScenarioSelected(object? sender, SelectionChangedEventArgs e)
    {
        // Also comes when the player itself moves the selection
        if (ScenarioList.SelectedIndex >= 0 && ScenarioList.SelectedIndex != _scenarios.Index)
            _scenarios.Show(ScenarioList.SelectedIndex);
    }

    private void OnPreviousClick(object? sender, RoutedEventArgs e) => _scenarios.Show(_scenarios.Index - 1);

    private void OnNextClick(object? sender, RoutedEventArgs e) => _scenarios.Show(_scenarios.Index + 1);

    private void OnPauseClick(object? sender, RoutedEventArgs e)
    {
        _scenarios.SetPaused(!_scenarios.IsPaused);
        PauseButton.Content = _scenarios.IsPaused ? "Resume" : "Pause";
    }

    private async void OnCaptureClick(object? sender, RoutedEventArgs e)
    {
        CaptureButton.IsEnabled = false;

        try
        {
            if (_pipeWire.IsCapturing)
            {
                await _pipeWire.StopAsync();
                ShowScenarios();
            }
            else
                await StartCaptureAsync();
        }
        catch (OperationCanceledException) when (_isClosed) { /* The window is gone with everything in it */ }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Failed to start or stop PipeWire preview");
            ShowScenarios(exception.Message);
        }
        finally
        {
            CaptureButton.IsEnabled = !_isClosed;
        }
    }

    private async Task StartCaptureAsync()
    {
        var options = new PipeWireFeedOptions(CaptureFramerateLimit,
            IsDmaBuf: DmaBufBox.IsChecked == true,
            IsCaptureOnly: CaptureOnlyBox.IsChecked == true,
            CopiesBuffers: CopyBuffersBox.IsChecked == true);

        HideScenarios();
        ShowStatus("Select a screen or window in the system dialog…");

        if (await _pipeWire.SelectAsync(_lifetime.Token) is not { } input)
        {
            ShowScenarios("Selection cancelled.");
            return;
        }

        _pattern?.Dispose();
        _pattern = null;
        _room.ShowCapture();
        _windows.Track(_room.Streams);

        try
        {
            _pipeWire.Start(input, options);
        }
        catch
        {
            // The desktop goes on showing that the screen is shared until its session is closed
            await _pipeWire.StopAsync();
            throw;
        }

        CaptureButton.Content = "Stop PipeWire";
        ShowStatus($"PipeWire node {input.NodeId} · {input.Width}×{input.Height}");
    }

    private void ShowStatus(string? text)
    {
        StatusText.Text = text;
        StatusText.IsVisible = !string.IsNullOrEmpty(text);
    }

    private void OnLanguageSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedItem is StringTable table)
        {
            Strings.SetLanguage(table.Code);
            _room.UpdateTexts();
        }
    }

    private void OnThemeSelected(object? sender, SelectionChangedEventArgs e)
    {
        // The first selection comes while the markup is loaded, with the theme the App starts with
        if (ThemeBox?.SelectedIndex is >= 0 and var index)
            App.ApplyTheme(ThemePresets.All[index]);
    }
}
