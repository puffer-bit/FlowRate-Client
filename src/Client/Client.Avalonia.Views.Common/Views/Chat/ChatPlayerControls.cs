using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Client.Views.Shared.Chat;

/// <summary>
/// The position slider, the time and the volume of a chat player, the same in every player of both apps.
/// While the position slider is dragged the time follows it and the player seeks once, on release;
/// the volume follows its slider at once. A drag is a held left button or any touch.
/// The player shows its state with <see cref="Show"/> and drops a drag with <see cref="Reset"/>.
/// </summary>
public sealed class ChatPlayerControls
{
    private readonly Slider _seekSlider;
    private readonly Slider _volumeSlider;
    private readonly TextBlock _volumeText;
    private readonly TextBlock _timeText;
    private readonly Button _volumeButton;
    private readonly Func<bool> _canSeek;
    private readonly Action<double> _seek;
    private readonly Func<double, Task> _setVolume;
    private bool _updating;
    private bool _seeking;
    private bool _changingVolume;
    private double _shownDuration;

    public ChatPlayerControls(Slider seekSlider, Slider volumeSlider, TextBlock volumeText, TextBlock timeText,
        Button volumeButton, Func<bool> canSeek, Action<double> seek, Func<double, Task> setVolume)
    {
        _seekSlider = seekSlider;
        _volumeSlider = volumeSlider;
        _volumeText = volumeText;
        _timeText = timeText;
        _volumeButton = volumeButton;
        _canSeek = canSeek;
        _seek = seek;
        _setVolume = setVolume;

        seekSlider.ValueChanged += OnSeek;
        seekSlider.AddHandler(InputElement.PointerPressedEvent, OnSeekPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        seekSlider.AddHandler(InputElement.PointerReleasedEvent, OnSeekReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        seekSlider.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => CompleteSeek(), RoutingStrategies.Bubble, handledEventsToo: true);
        volumeSlider.ValueChanged += OnVolumeChanged;
        volumeSlider.AddHandler(InputElement.PointerPressedEvent, OnVolumePressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        volumeSlider.AddHandler(InputElement.PointerReleasedEvent, OnVolumeReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        volumeSlider.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => CompleteVolumeChange(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>
    /// Puts the state of the playback on the controls, leaving alone the slider that is being dragged.
    /// The time shows <paramref name="shownDuration"/> when it is given: a video knows its length from
    /// the server before it is opened, while the slider waits for the real one.
    /// </summary>
    public void Show(double duration, double position, double volume, double? shownDuration = null)
    {
        _shownDuration = shownDuration ?? duration;
        _updating = true;
        try
        {
            if (!_seeking)
            {
                _seekSlider.Maximum = Math.Max(1, duration);
                // Until the length is known the position has nothing to be a part of
                _seekSlider.Value = duration > 0 ? position : 0;
            }
            _seekSlider.IsEnabled = duration > 0;
            if (!_changingVolume)
            {
                _volumeSlider.Value = volume * 100;
                _volumeText.Text = $"{_volumeSlider.Value:0}%";
            }
        }
        finally { _updating = false; }
        UpdateTime(_seeking ? _seekSlider.Value : position);
    }

    /// <summary>Drops a drag in progress and closes the volume popup.</summary>
    public void Reset()
    {
        _seeking = false;
        _changingVolume = false;
        _volumeButton.Flyout?.Hide();
    }

    private static string FormatTime(double seconds) =>
        TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    private void UpdateTime(double position) => _timeText.Text = $"{FormatTime(position)} / {FormatTime(_shownDuration)}";

    // A mouse drags with the left button only; a finger or a pen always drags
    private static bool IsDragStart(PointerPressedEventArgs e, Slider slider) =>
        e.Pointer.Type != PointerType.Mouse || e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed;

    private static bool IsDragEnd(PointerReleasedEventArgs e) =>
        e.Pointer.Type != PointerType.Mouse || e.InitialPressMouseButton == MouseButton.Left;

    private void OnSeek(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updating || !_canSeek())
            return;
        UpdateTime(e.NewValue);
        if (!_seeking)
            _seek(e.NewValue);
    }

    private void OnSeekPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_seekSlider.IsEnabled && IsDragStart(e, _seekSlider))
            _seeking = true;
    }

    private void OnSeekReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (IsDragEnd(e))
            CompleteSeek();
    }

    private void CompleteSeek()
    {
        if (!_seeking)
            return;
        _seeking = false;
        if (_canSeek())
            _seek(_seekSlider.Value);
    }

    // The sound follows the slider while it is dragged
    private void OnVolumeChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updating)
            return;
        _volumeText.Text = $"{e.NewValue:0}%";
        ApplyVolume();
    }

    private void OnVolumePressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsDragStart(e, _volumeSlider))
            _changingVolume = true;
    }

    private void OnVolumeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (IsDragEnd(e))
            CompleteVolumeChange();
    }

    private void CompleteVolumeChange()
    {
        if (!_changingVolume)
            return;
        _changingVolume = false;
        ApplyVolume();
    }

    private async void ApplyVolume()
    {
        await _setVolume(_volumeSlider.Value / 100);
    }
}
