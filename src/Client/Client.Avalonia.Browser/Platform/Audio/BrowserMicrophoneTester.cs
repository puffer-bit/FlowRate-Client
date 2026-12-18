using System;
using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using Client.Application.Ports;
using Client.Core.Settings;

namespace Client.Browser.Platform.Audio;

/// <summary>
/// The microphone test over audio.js: the chain of a session in the browser, with its level, its voice gate
/// and the loopback. The browser asks for the microphone asynchronously, so a refusal comes as
/// <see cref="Failed"/> after <see cref="Start"/> has returned.
/// </summary>
internal sealed class BrowserMicrophoneTester : IMicrophoneTester
{
    private readonly JSObject _test;
    private bool _isDisposed;

    public BrowserMicrophoneTester()
    {
        _test = BrowserAudio.CreateTest(OnEvent);
    }

    public event Action<double>? LevelChanged;
    public event Action<string>? Failed;
    public event Action<bool>? GateChanged;

    public bool IsRunning { get; private set; }

    public MicrophoneTestError? Start(string? deviceId, double volume, bool isLoopbackEnabled,
        NoiseSuppressionLevel noiseSuppression, VoiceGateOptions? voiceGate, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled)
    {
        if (_isDisposed)
            return MicrophoneTestError.Unexpected;

        IsRunning = true;
        BrowserAudio.StartTest(_test, deviceId, volume, isLoopbackEnabled, (int)noiseSuppression,
            isEchoCancellationEnabled, isAutoGainControlEnabled, voiceGate?.ThresholdDb ?? double.NaN,
            voiceGate?.IsVoiceDetectionEnabled ?? false, voiceGate?.IsAdaptiveThresholdEnabled ?? false);
        return null;
    }

    public void Stop()
    {
        IsRunning = false;
        if (!_isDisposed)
            BrowserAudio.StopTest(_test);
    }

    public void SetVolume(double volume)
    {
        if (!_isDisposed)
            BrowserAudio.SetTestVolume(_test, volume);
    }

    public void SetLoopbackEnabled(bool isEnabled)
    {
        if (!_isDisposed)
            BrowserAudio.SetTestLoopback(_test, isEnabled);
    }

    public void SetVoiceGate(VoiceGateOptions? voiceGate)
    {
        if (!_isDisposed)
            BrowserAudio.SetTestGate(_test, voiceGate?.ThresholdDb ?? double.NaN, voiceGate?.IsVoiceDetectionEnabled ?? false,
                voiceGate?.IsAdaptiveThresholdEnabled ?? false);
    }

    // See TestEvent in audio.js
    private void OnEvent(int kind, string text)
    {
        switch (kind)
        {
            case 0:
                LevelChanged?.Invoke(ToMeter(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture)));
                break;
            case 1:
                GateChanged?.Invoke(text == "1");
                break;
            case 2:
                IsRunning = false;
                Failed?.Invoke(text);
                break;
        }
    }

    // The meter of the settings is 0..1 on a decibel scale from the lowest threshold, as the desktop tester
    // reports it
    private const double MeterFloorDb = AudioSettings.MinVoiceGateThresholdDb;

    private static double ToMeter(double peak)
    {
        if (peak <= 0)
            return 0;

        var decibels = 20 * Math.Log10(peak);
        return Math.Clamp((decibels - MeterFloorDb) / -MeterFloorDb, 0, 1);
    }

    public void Dispose()
    {
        if (_isDisposed)
            return;

        Stop();
        _isDisposed = true;
        _test.Dispose();
    }
}
