using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Client.Application.Ports;
using Client.Core.Settings;
using Client.LibWebRTC.Native;
using Client.LibWebRTC.Transport;
using Microsoft.Extensions.Logging;

namespace Client.Browser.Platform.Media;

/// <summary>
/// The peer of a hybrid session in the browser, over the RTCPeerConnection of wwwroot/media/peer.js: the
/// rounds of the desktop shim, a microphone of getUserMedia and the voices played through WebAudio. Voice
/// only: it neither sends nor shows screens or cameras.
/// </summary>
/// <remarks>
/// The browser runs .NET on its one thread, so the calls of the module come on it, after the call that
/// started them has returned. <see cref="MediaPeerWorker"/> still stands in front of it: the transport takes
/// no callback while it holds its own lock.
/// </remarks>
internal sealed partial class BrowserMediaPeer : IMediaPeer
{
    public const string ModuleName = "flowrate-media";

    /// <summary>Where the module is, from the folder of dotnet.js.</summary>
    public const string ModuleUrl = "../media/peer.js";

    private readonly IMediaPeerListener _listener;
    private readonly ILogger _logger;
    private readonly JSObject _peer;
    private bool _isClosed;

    public BrowserMediaPeer(IMediaPeerListener listener, ILogger logger)
    {
        _listener = listener;
        _logger = logger;
        _peer = Create(OnEvent);
    }

    public void Negotiate(string offer, IReadOnlyList<SendSection> sends) =>
        Run(() => NegotiateJs(_peer, offer, SendsJson(sends)));

    public void Offer(IReadOnlyList<SendSection> sends) => Run(() => OfferJs(_peer, SendsJson(sends)));

    public void Answer(string answer) => Run(() => AnswerJs(_peer, answer));

    // Only what the module needs of a section: the browser sends the microphone and nothing else, so the
    // sources of the desktop never get here
    private static string SendsJson(IReadOnlyList<SendSection> sends)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var send in sends)
            {
                writer.WriteStartObject();
                writer.WriteString("mid", send.Mid);
                writer.WriteString("kind", send.Kind);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public void SetMicrophoneEnabled(bool isEnabled) => Run(() => SetMicrophoneEnabledJs(_peer, isEnabled));

    /// <summary>
    /// Asks the browser for the microphone; the answer comes later. Refused, the session is only listened to,
    /// as on Android without the permission: so this never fails the transport.
    /// </summary>
    public bool SetMicrophone(AudioInput input, NoiseSuppressionLevel noiseSuppression, bool isEchoCancellationEnabled,
        bool isAutoGainControlEnabled)
    {
        if (input is not DeviceAudioInput device)
            return false;

        // The level as it is: audio.js turns on the suppressor of the browser for the levels between, RNNoise for
        // the neural ones, both for NeuralAndWebRtc
        Run(() => SetMicrophoneJs(_peer, device.DeviceId, (int)noiseSuppression, isEchoCancellationEnabled,
            isAutoGainControlEnabled));
        return true;
    }

    public void SetMicrophoneVolume(double volume) => Run(() => SetMicrophoneVolumeJs(_peer, volume));

    public void StopMicrophone() => Run(() => StopMicrophoneJs(_peer));

    /// <summary>
    /// The gate decides as the one of the desktop, in the worklet of the microphone: by the level, and by the
    /// voice detection of RNNoise where it is turned on and rnnoise.wasm loaded.
    /// </summary>
    public void SetVoiceGate(VoiceGateOptions? voiceGate) =>
        Run(() => SetVoiceGateJs(_peer, voiceGate?.ThresholdDb ?? double.NaN, voiceGate?.IsVoiceDetectionEnabled ?? false,
            voiceGate?.IsAdaptiveThresholdEnabled ?? false));

    public void SetVolume(string mid, double volume) => Run(() => SetVolumeJs(_peer, mid, volume));

    public void SetJitterBuffer(string mid, int minDelayMs) => Run(() => SetJitterBufferJs(_peer, mid, minDelayMs));

    // The browser gives one report of getStats, the same whether detailed or not: isDetailed changes nothing here
    public void RequestStats(bool isDetailed) => Run(() => RequestStatsJs(_peer));

    public void Dispose()
    {
        if (_isClosed)
            return;

        _isClosed = true;
        try
        {
            CloseJs(_peer);
        }
        finally
        {
            _peer.Dispose();
        }
    }

    private void Run(Action call)
    {
        if (!_isClosed)
            call();
    }

    // The callback of the module: what happened, and up to two texts that go with it, see Event in peer.js
    private void OnEvent(int kind, string first, string second)
    {
        if (_isClosed)
            return;

        try
        {
            switch (kind)
            {
                case 0:
                    _listener.OnConnectionChanged((WebRTCConnectionState)int.Parse(first, CultureInfo.InvariantCulture));
                    break;
                case 1:
                    _listener.OnNegotiated(first);
                    break;
                case 2:
                    _listener.OnOffered(first);
                    break;
                case 3:
                    _listener.OnFailed(first);
                    break;
                case 4:
                    OnStats(first, second);
                    break;
                case 5:
                    LogMicrophoneRefused(_logger, first);
                    break;
                case 6:
                    LogMicrophoneLost(_logger);
                    break;
            }
        }
        catch (Exception exception)
        {
            // An exception may not go back into JavaScript, which has nothing to do with it
            LogCallbackFailed(_logger, exception, kind);
        }
    }

    private void OnStats(string json, string microphone)
    {
        var stats = StatsReader.Read(json);
        var microphoneLevel = double.TryParse(microphone, NumberStyles.Float, CultureInfo.InvariantCulture, out var level) ? level : 0;

        // The microphone as the module measures it, before the track that mutes it, as the desktop does
        var levels = stats.Levels.Where(voice => voice.Mid != null).Append(new VoiceLevel(null, microphoneLevel)).ToArray();
        _listener.OnStats(stats with { Levels = levels });
    }

    /// <summary>
    /// Loads the module once, before the first session; the page has it from then on. After audio.js, which
    /// it imports.
    /// </summary>
    public static Task LoadModuleAsync() => JSHost.ImportAsync(ModuleName, ModuleUrl);

    [JSImport("create", ModuleName)]
    private static partial JSObject Create(
        [JSMarshalAs<JSType.Function<JSType.Number, JSType.String, JSType.String>>] Action<int, string, string> callback);

    [JSImport("negotiate", ModuleName)]
    private static partial void NegotiateJs(JSObject peer, string offer, string sendsJson);

    [JSImport("offer", ModuleName)]
    private static partial void OfferJs(JSObject peer, string sendsJson);

    [JSImport("answer", ModuleName)]
    private static partial void AnswerJs(JSObject peer, string sdp);

    [JSImport("setMicrophone", ModuleName)]
    private static partial void SetMicrophoneJs(JSObject peer, string? deviceId, int noiseSuppression, bool echoCancellation,
        bool autoGainControl);

    [JSImport("setMicrophoneEnabled", ModuleName)]
    private static partial void SetMicrophoneEnabledJs(JSObject peer, bool isEnabled);

    [JSImport("setMicrophoneVolume", ModuleName)]
    private static partial void SetMicrophoneVolumeJs(JSObject peer, double volume);

    [JSImport("stopMicrophone", ModuleName)]
    private static partial void StopMicrophoneJs(JSObject peer);

    [JSImport("setVoiceGate", ModuleName)]
    private static partial void SetVoiceGateJs(JSObject peer, double thresholdDb, bool isVoiceDetectionEnabled,
        bool isAdaptiveThresholdEnabled);

    [JSImport("setVolume", ModuleName)]
    private static partial void SetVolumeJs(JSObject peer, string mid, double volume);

    [JSImport("setJitterBuffer", ModuleName)]
    private static partial void SetJitterBufferJs(JSObject peer, string mid, int minDelayMs);

    [JSImport("requestStats", ModuleName)]
    private static partial void RequestStatsJs(JSObject peer);

    [JSImport("close", ModuleName)]
    private static partial void CloseJs(JSObject peer);

    [LoggerMessage(LogLevel.Warning, "The browser did not give the microphone, the session is only listened to: {Error}")]
    private static partial void LogMicrophoneRefused(ILogger logger, string error);

    [LoggerMessage(LogLevel.Warning, "The microphone was disconnected during the session, the default one is captured")]
    private static partial void LogMicrophoneLost(ILogger logger);

    [LoggerMessage(LogLevel.Error, "A callback of the browser peer failed, event {Kind}")]
    private static partial void LogCallbackFailed(ILogger logger, Exception exception, int kind);
}
