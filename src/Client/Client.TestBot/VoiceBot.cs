using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Client.Core.Sessions;
using Client.Core.Media;
using Client.Core.Coordinator;
using Client.Core.Sessions.Hybrid;
using Client.Application.Coordinator;
using Client.Application.Ports;
using Client.Application.Sessions.Hybrid;
using Client.GStreamer.Audio;
using Client.GStreamer.Video;
using Client.Core.Settings;
using Client.Hybrid;
using Client.TestBot.Accounts;

namespace Client.TestBot;

/// <summary>
/// One bot: a regular user that connects to the coordinator, joins a voice session through the
/// same requests the desktop client sends, and plays <see cref="AudioInput"/> into it.
/// </summary>
internal sealed partial class VoiceBot
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    private readonly int _index;
    private readonly BotOptions _options;
    private readonly AudioInput _input;
    private readonly IServiceProvider _services;
    private readonly HybridSessions _hybrid;
    private readonly ILogger<VoiceBot> _logger;
    private readonly LoadStats _stats;
    private readonly BotAccountStore _accounts;
    private readonly BotOwner? _owner;
    private readonly string _profileId;

    private ICoordinatorSession? _coordinator;
    private HybridSessionConnection? _connection;

    // --play: the voice is PCM the player writes; --record: the voices heard go into WAV files
    private readonly AudioPlayer? _player;
    private readonly VoiceRecorder? _recorder;

    // --voice-log: what the network did to the voices heard
    private readonly VoiceLog? _voiceLog;

    // --stream: a video into a picture and a sound of its own; --camera: a picture the bot draws
    private readonly VideoPlayer? _videoPlayer;
    private readonly RawVideoInput? _streamPicture;
    private readonly PcmAudioInput? _streamSound;
    private readonly RawVideoInput? _drawnCamera;
    private HybridSessionModel? _sessionModel;

    // Whether the screen should be on right now; a reconnect brings it back only then
    private bool _isScreenWanted;

    // Whether shared screens should be watched right now; toggled by --watch-interval
    private bool _isWatchWanted;

    // Frames received per user since the last report; touched on the threads of the video tracks
    private readonly Dictionary<int, ReceivedVideo> _receivedVideo = [];
    private readonly Lock _receivedVideoLock = new();

    // Users whose audio arrives right now, ourselves included; touched on a timer thread of the transport
    private readonly HashSet<int> _heardUsers = [];
    private readonly Lock _heardUsersLock = new();

    private string Name => $"Bot {_index + 1}";

    /// <param name="owner">Makes the bot accounts and gives them codes, with <see cref="BotOptions.BotAccounts"/>.</param>
    public VoiceBot(int index, BotOptions options, AudioInput input, IServiceProvider services,
        HybridSessions hybrid, LoadStats stats, BotOwner? owner)
    {
        _stats = stats;
        _index = index;
        _options = options;
        _input = input;

        if (options.Play != null)
        {
            var pcm = new PcmAudioInput();
            _input = pcm;
            _player = new AudioPlayer(pcm, services.GetRequiredService<ILogger<AudioPlayer>>());
        }

        if (options.Stream != null)
        {
            _streamPicture = new RawVideoInput(1280, 720);

            // The sound of a screen is stereo; a camera has none, so its sound goes as the voice
            _streamSound = new PcmAudioInput(options.StreamAsCamera ? 1 : 2);

            if (options.StreamAsCamera)
                _input = _streamSound;

            _videoPlayer = new VideoPlayer(_streamPicture, _streamSound, services.GetRequiredService<ILogger<VideoPlayer>>());
        }

        if (options.Camera)
            _drawnCamera = new RawVideoInput(640, 360, 15);

        if (options.Record is { } folder)
            _recorder = new VoiceRecorder(Path.Combine(folder, $"bot{index + 1}"),
                services.GetRequiredService<ILogger<VoiceRecorder>>());

        if (options.VoiceLog is { } voiceLog)
            _voiceLog = new VoiceLog(
                index == 0 ? voiceLog : Path.ChangeExtension(voiceLog, $".{index + 1}{Path.GetExtension(voiceLog)}"),
                services.GetRequiredService<ILogger<VoiceLog>>());

        _services = services;
        _hybrid = hybrid;
        _logger = services.GetRequiredService<ILogger<VoiceBot>>();
        _accounts = services.GetRequiredService<BotAccountStore>();
        _owner = owner;
        _profileId = options.BotAccounts
            ? BotOwner.BotProfileId(options, index)
            : $"{options.Host}-{options.Port}-{index + 1}";
    }

    /// <summary>
    /// Joins the session, starts the voice and keeps it running until <paramref name="cancellationToken"/> fires.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _coordinator = ActivatorUtilities.CreateInstance<CoordinatorSession>(_services);

        var connectStarted = Stopwatch.GetTimestamp();
        var state = _options.BotAccounts
            ? await ConnectAsBotAsync(_coordinator, cancellationToken)
            : await ConnectAsUserAsync(_coordinator);

        if (state != CoordinatorState.Connected)
            throw new InvalidOperationException($"{Name}: failed to connect: {state}");

        _stats.Connected(Stopwatch.GetElapsedTime(connectStarted));
        _isCounted = true;
        _coordinator.StateChanged += state =>
        {
            _voiceLog?.CoordinatorChanged(state);

            // Counted once per drop and once per return, whatever states lie between
            if (state == CoordinatorState.Connected && !_isCounted)
            {
                _isCounted = true;
                _stats.Connected(TimeSpan.Zero);
            }
            else if (state != CoordinatorState.Connected && _isCounted)
            {
                _isCounted = false;
                _stats.Disconnected();
            }
        };

        await _accounts.SavePhraseAsync(_profileId, _coordinator.TakeNewRecoveryPhrase());
        var user = _coordinator.GetCurrentUser();
        Log($"connected as {user.Username}{(user.IsBot ? $" ({user.Kind})" : string.Empty)}");

        if (_options.ChatInterval is { } chatInterval)
        {
            await PrepareChatAsync(_coordinator);
            _ = ChatForeverAsync(chatInterval, cancellationToken);
        }

        if (!_options.Voice)
        {
            await WaitForeverAsync(cancellationToken);
            return;
        }

        _sessionModel = await FindSessionAsync(_coordinator);
        _isScreenWanted = _options.Screen && _options.ScreenDelay == null;
        _isWatchWanted = _options.Watch;

        await JoinSessionAsync(cancellationToken);

        if (_options.Play is { } play)
            _ = PlayOnceAsync(play, cancellationToken);

        if (_options.Stream is { } stream)
            _ = StreamOnceAsync(stream, cancellationToken);

        if (_drawnCamera is { } drawn)
            _ = DrawCameraForeverAsync(drawn, cancellationToken);

        if (_options.ScreenDelay is { } screenDelay)
            _ = StartScreenLaterAsync(screenDelay, cancellationToken);

        if (!_options.Quiet)
            _ = ReportVideoForeverAsync(cancellationToken);

        if (_options.ScreenInterval is { } screenInterval)
            _ = ToggleScreenForeverAsync(screenInterval, cancellationToken);

        if (_options.WatchInterval is { } watchInterval)
            _ = ToggleWatchForeverAsync(watchInterval, cancellationToken);

        if (_options.RejoinInterval is { } rejoinInterval)
            _ = RejoinForeverAsync(rejoinInterval, cancellationToken);

        try
        {
            if (_options.MuteInterval is { } interval && !IsListener)
                await ToggleMuteForeverAsync(interval, cancellationToken);
            else
                await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    /// <summary>
    /// Logs in with the recovery phrase of the account as a temporary device, which leaves no device behind; the
    /// first run registers the account.
    /// </summary>
    private async Task<CoordinatorState> ConnectAsUserAsync(ICoordinatorSession coordinator)
    {
        var phrase = await _accounts.LoadPhraseAsync(_profileId);
        LoginPlan login = phrase != null ? new RecoveryLoginPlan(phrase, Temporary: true) : new RegisterLoginPlan();
        return await BotLogin.ConnectAsync(coordinator, _options, login, Log);
    }

    /// <summary>
    /// Logs in as the bot account: as its saved device, or with a login code (the one given, or one from the owner)
    /// which adds a device kept for the next runs. A device that has ended, because a new code was given or the bot
    /// was deleted, is replaced through the owner once.
    /// </summary>
    private async Task<CoordinatorState> ConnectAsBotAsync(ICoordinatorSession coordinator,
        CancellationToken cancellationToken)
    {
        var saved = await _accounts.LoadDeviceAsync(_profileId);
        if (saved != null)
        {
            var state = await BotLogin.ConnectAsync(coordinator, _options,
                new DeviceLoginPlan(saved.DeviceId, saved.KeyName), Log);
            if (state != CoordinatorState.DeviceEnded)
                return await KeepDeviceAsync(coordinator, state);

            Log("the saved device has ended, logging in with a new code");
            await _accounts.ForgetDeviceAsync(_profileId);
        }

        string code;
        if (_options.BotCode != null && (saved == null || _owner == null))
            code = _options.BotCode;
        else if (_owner != null)
            code = (await _owner.GetCodeAsync(_index, saved?.UserId, cancellationToken)).Code.Code;
        else
            throw new InvalidOperationException(
                $"{Name}: no login code: give a new one with --bot-code, or an owner with --owner-code");

        return await KeepDeviceAsync(coordinator,
            await BotLogin.ConnectAsync(coordinator, _options, new LoginCodeLoginPlan(code), Log));
    }

    /// <summary>Remembers the device of a bot that logged in, and forgets it once the server ends it.</summary>
    private async Task<CoordinatorState> KeepDeviceAsync(ICoordinatorSession coordinator, CoordinatorState state)
    {
        if (state != CoordinatorState.Connected)
            return state;

        if (BotLogin.DeviceOf(coordinator) is { } device)
            await _accounts.SaveDeviceAsync(_profileId, device);

        if (!coordinator.GetCurrentUser().IsBot)
            Log("warning: the login code is of a person, not of a bot account");

        coordinator.DeviceEnded += reason =>
        {
            Log($"the device was ended by the server: {reason?.ToString() ?? "unknown"}");
            _ = _accounts.ForgetDeviceAsync(_profileId);
        };
        coordinator.UserDeleted += userId =>
        {
            if (userId == coordinator.GetCurrentUser().Id)
                Log("the bot account was deleted");
        };
        return state;
    }

    private static async Task WaitForeverAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    /// <summary>
    /// Joins the session as any host on the SDK does, and starts the voice, and the screen if it is wanted. The
    /// connection brings them back by itself after the transport is lost, and watches the screens it is asked to.
    /// </summary>
    private async Task JoinSessionAsync(CancellationToken cancellationToken)
    {
        var coordinator = _coordinator!;
        var sessionModel = _sessionModel!;
        var self = coordinator.GetCurrentUser().Id;

        var joinStarted = Stopwatch.GetTimestamp();
        HybridSessionConnection connection;

        try
        {
            connection = await _hybrid.JoinAsync(coordinator, sessionModel, cancellationToken);
        }
        catch (HybridSessionJoinException exception)
        {
            throw new InvalidOperationException($"{Name}: failed to join \"{sessionModel.Name}\": {exception.Error}");
        }

        _connection = connection;
        var wasReady = false;

        connection.ErrorOccurred += message => Log($"session error: {message}");
        connection.ScreenShareChanged += (userId, isSharing) =>
        {
            if (userId != self)
                Log($"user {userId} {(isSharing ? "started" : "stopped")} sharing a screen");
        };
        connection.ScreenFrameReady += OnVideoFrame;
        connection.CameraFrameReady += OnVideoFrame;
        connection.SpeakingChanged += (userId, isSpeaking) =>
        {
            lock (_heardUsersLock)
            {
                if (isSpeaking)
                    _heardUsers.Add(userId);
                else
                    _heardUsers.Remove(userId);
            }
        };
        connection.StateChanged += state =>
        {
            if (state == HybridSessionState.Connected && wasReady)
                Log("transport reconnected, the voice and the screen come back");
        };
        connection.Closed += closed =>
        {
            _voiceLog?.Closed(closed.Reason.ToString());

            if (closed.Reason != HybridSessionCloseReason.Left)
                Log($"out of the session: {closed.Reason} {closed.Message}");
        };
        connection.WatchesAllScreens = _isWatchWanted;
        // A bot receives nothing unasked: the voices for the speaking report, the cameras while watching
        _ = connection.SetMediaReceivingAsync(voices: true, cameras: _isWatchWanted);

        if (_recorder is { } recorder)
            connection.VoiceAudioReceived += recorder.Write;

        if (_voiceLog is { } voiceLog)
            WriteVoiceLog(voiceLog, connection, self);

        if ((_recorder != null || _voiceLog != null) && !connection.SetAudioReceiving(true))
            Log("failed to listen: the libwebrtc next to the executable cannot hand the voices out, rebuild it");

        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeout.CancelAfter(ConnectTimeout);

            try
            {
                await connection.WaitUntilReadyAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException($"{Name}: the WebRTC transport did not connect");
            }
        }

        wasReady = true;
        _stats.Joined(Stopwatch.GetElapsedTime(joinStarted));
        _isJoinCounted = true;
        Log($"joined \"{sessionModel.Name}\"");

        // The processing the bot always had: the noise suppression and the gain of the desktop client
        var voiceResult = await connection.StartVoiceAsync(_input, new HybridVoiceOptions
        {
            Volume = _options.Volume,
            IsMuted = IsListener,
            NoiseSuppression = NoiseSuppressionLevel.Moderate,
            AutoGainControl = true
        });

        if (!voiceResult.IsSuccess)
            throw new InvalidOperationException($"{Name}: failed to start the voice: {voiceResult}");

        CountVoice(true);
        Log($"playing {Describe(_input)}{(IsListener ? ", muted: listener" : "")}");

        if (_isScreenWanted)
            await StartScreenAsync();

        if (_streamPicture is { } picture)
        {
            var settings = new ScreenShareSettings { Framerate = picture.Framerate };
            var streamResult = _options.StreamAsCamera
                ? await connection.StartCameraAsync(picture, settings)
                : await connection.StartScreenShareAsync(picture, settings, _streamSound);

            Log(streamResult.IsSuccess
                ? $"showing {_options.Stream} as {(_options.StreamAsCamera ? "a camera" : "a screen")}"
                : $"failed to show the stream: {streamResult}");
        }

        if (_drawnCamera is { } camera)
        {
            var cameraResult = await connection.StartCameraAsync(camera,
                new ScreenShareSettings { Framerate = camera.Framerate });
            Log(cameraResult.IsSuccess ? "sending a drawn camera" : $"failed to send the camera: {cameraResult}");
        }
    }

    private static void WriteVoiceLog(VoiceLog log, HybridSessionConnection connection, int self)
    {
        var epoch = connection.Session.ClientEpoch;

        log.Joined(self);
        connection.VoiceAudioReceived += log.Hear;
        connection.Session.PerfSampled += log.Measured;
        connection.StateChanged += state =>
        {
            // Each join has an epoch of its own, a transport that recovered keeps the old one
            var isNew = connection.Session.ClientEpoch != epoch;

            if (state == HybridSessionState.Connected)
                epoch = connection.Session.ClientEpoch;

            log.TransportChanged(state, isNew);
        };
    }

    private async Task ToggleWatchForeverAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken);

                _isWatchWanted = !_isWatchWanted;

                if (_connection is { } connection)
                {
                    connection.WatchesAllScreens = _isWatchWanted;
                    _ = connection.SetMediaReceivingAsync(voices: true, cameras: _isWatchWanted);
                }

                Log(_isWatchWanted ? "watching the shared screens" : "stopped watching the shared screens");
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    /// <summary>
    /// Leaves the session and joins it again every <paramref name="interval"/>, each time with a new transport.
    /// </summary>
    private async Task RejoinForeverAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            for (var count = 1; ; count++)
            {
                await Task.Delay(interval, cancellationToken);

                if (_connection is { } connection)
                    await connection.LeaveAsync();

                _connection = null;
                CountLeft();

                await JoinSessionAsync(cancellationToken);
                Log($"rejoined {count} time(s)");
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
        catch (Exception exception)
        {
            Log($"failed to rejoin: {exception.Message}");
        }
    }

    private bool IsListener => _index >= (_options.Speakers ?? int.MaxValue);

    private async Task StartScreenAsync()
    {
        // Another pitch than the voice tone, so the two can be told apart by ear
        var result = await _connection!.StartScreenShareAsync(new TestPatternVideoInput(),
            new ScreenShareSettings { Framerate = _options.ScreenFramerate },
            _options.ScreenAudio ? new ToneAudioInput(660) : null);

        if (result.IsSuccess)
            CountScreen(true);

        Log(result.IsSuccess
            ? _options.ScreenAudio ? "sharing a test picture with a tone" : "sharing a test picture"
            : $"failed to share the screen: {result}");
    }

    private async Task StartScreenLaterAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _isScreenWanted = true;
        await StartScreenAsync();
    }

    private async Task ToggleScreenForeverAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken);

                _isScreenWanted = !_isScreenWanted;

                if (_isScreenWanted)
                {
                    await StartScreenAsync();
                    continue;
                }

                var result = await _connection!.StopScreenShareAsync();

                if (result.IsSuccess)
                    CountScreen(false);

                Log(result.IsSuccess
                    ? "stopped sharing the screen"
                    : $"failed to stop sharing the screen: {result}");
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    /// <summary>Plays --play once through the player of the SDK, then the voice stays silent.</summary>
    private async Task PlayOnceAsync(string source, CancellationToken cancellationToken)
    {
        try
        {
            await _player!.PlayAsync(source, cancellationToken);
            Log($"played {source} to its end");
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
        catch (InvalidOperationException exception)
        {
            Log($"failed to play: {exception.Message}");
        }
    }

    /// <summary>Plays --stream once through the video player of the SDK; the last picture stays.</summary>
    private async Task StreamOnceAsync(string source, CancellationToken cancellationToken)
    {
        try
        {
            await _videoPlayer!.PlayAsync(source, cancellationToken);
            Log($"streamed {source} to its end");
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
        catch (InvalidOperationException exception)
        {
            Log($"failed to stream: {exception.Message}");
        }
    }

    /// <summary>
    /// Draws the camera of --camera: a square of the colour of the bot going round the picture, written on the clock
    /// of the bot rather than of the input, as a host that renders on its own does.
    /// </summary>
    private async Task DrawCameraForeverAsync(RawVideoInput camera, CancellationToken cancellationToken)
    {
        const int Side = 60;
        var frame = new byte[camera.FrameSize];
        var hue = _index * 67 % 360;
        var (red, green, blue) = FromHue(hue);

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / camera.Framerate));

            for (var tick = 0; await timer.WaitForNextTickAsync(cancellationToken); tick++)
            {
                if (_options.CameraNoise)
                    Random.Shared.NextBytes(frame);
                else
                    Array.Clear(frame);

                var angle = tick * 0.08;
                var left = (int)((camera.Width - Side) / 2.0 * (1 + Math.Cos(angle)));
                var top = (int)((camera.Height - Side) / 2.0 * (1 + Math.Sin(angle)));

                for (var y = top; y < top + Side; y++)
                for (var x = left; x < left + Side; x++)
                {
                    var offset = (y * camera.Width + x) * 4;
                    frame[offset] = blue;
                    frame[offset + 1] = green;
                    frame[offset + 2] = red;
                }

                camera.WriteFrame(frame);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    private static (byte Red, byte Green, byte Blue) FromHue(int hue)
    {
        var x = (byte)(255 * (1 - Math.Abs(hue / 60.0 % 2 - 1)));

        return (hue / 60) switch
        {
            0 => (255, x, 0),
            1 => (x, 255, 0),
            2 => (0, 255, x),
            3 => (0, x, 255),
            4 => (x, 0, 255),
            _ => (255, 0, x)
        };
    }

    private void OnVideoFrame(int userId, RawVideoFrame frame)
    {
        // Read before the frame is gone; the stamp says when the test picture was drawn, on this machine
        var latency = frame.Gpu == null &&
                      TestPatternStamp.TryRead(frame.DataPtr, frame.Width, frame.Height, frame.Stride, out var drawn)
            ? (double?)(int)(TestPatternStamp.Now() - drawn)
            : null;

        // Our own preview never left the machine, so it stays out of the counters of all bots
        _stats.VideoFrame(userId == _coordinator?.GetCurrentUser().Id ? null : latency);

        lock (_receivedVideoLock)
        {
            if (!_receivedVideo.TryGetValue(userId, out var received))
                _receivedVideo[userId] = received = new ReceivedVideo();

            received.Count++;
            (received.Width, received.Height) = (frame.Width, frame.Height);

            if (latency is { } milliseconds)
                received.Latencies.Add(milliseconds);
        }
    }

    /// <summary>
    /// Tells every few seconds whose video arrives and how fast, and whose audio is heard.
    /// </summary>
    private async Task ReportVideoForeverAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(5);

        try
        {
            while (true)
            {
                await Task.Delay(interval, cancellationToken);

                KeyValuePair<int, ReceivedVideo>[] received;

                lock (_receivedVideoLock)
                {
                    received = _receivedVideo.ToArray();
                    _receivedVideo.Clear();
                }

                var self = _coordinator?.GetCurrentUser().Id;

                foreach (var (userId, video) in received)
                {
                    var latencies = video.Latencies.Order().ToArray();

                    Log($"video of user {userId}{(userId == self ? " (own preview)" : "")}: " +
                        $"{video.Width}x{video.Height}, {video.Count / interval.TotalSeconds:0.#} fps" +
                        (latencies.Length == 0
                            ? ""
                            : $", latency p50 {LoadStats.Percentile(latencies, 0.5):0} ms, " +
                              $"p95 {LoadStats.Percentile(latencies, 0.95):0} ms, max {latencies[^1]:0} ms" +
                              (latencies.Length < video.Count ? $", {video.Count - latencies.Length} frames unstamped" : "")));
                }

                int[] heard;

                lock (_heardUsersLock)
                    heard = _heardUsers.Order().ToArray();

                Log($"audio of users: {(heard.Length == 0 ? "none" : string.Join(", ", heard))}");
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled on purpose: nothing is left to do
        }
    }

    private async Task ToggleMuteForeverAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (true)
        {
            await Task.Delay(interval, cancellationToken);

            var mute = !_connection!.IsMicrophoneMuted;
            var result = await _connection.SetMicrophoneMutedAsync(mute);

            Log(result.IsSuccess
                ? (mute ? "muted" : "unmuted")
                : $"failed to {(mute ? "mute" : "unmute")}: {result}");
        }
    }

    /// <summary>
    /// Leaves the session and disconnects. Safe to call after a failed <see cref="RunAsync"/>.
    /// </summary>
    public async Task StopAsync()
    {
        _player?.Dispose();
        _videoPlayer?.Dispose();

        // Leaving takes the transport down first, see HybridSessionConnection.CloseAsync
        try
        {
            if (_connection is { } connection)
                await connection.LeaveAsync();
        }
        catch (Exception exception)
        {
            Log($"failed to leave the session: {exception.Message}");
        }

        CountLeft();

        if (_isCounted)
        {
            _isCounted = false;
            _stats.Disconnected();
        }

        if (_recorder is { } recorder)
        {
            await recorder.DisposeAsync();
            Log($"recorded the voices into {recorder.Folder}");
        }

        if (_voiceLog is { } voiceLog)
            await voiceLog.DisposeAsync();

        try
        {
            if (_coordinator is { ConnectionStatus: CoordinatorState.Connected })
                await _coordinator.Disconnect();
        }
        catch (Exception exception)
        {
            Log($"failed to disconnect: {exception.Message}");
        }

        Log("stopped");
    }

    private async Task<HybridSessionModel> FindSessionAsync(ICoordinatorSession coordinator)
    {
        var voiceSessions = await GetVoiceSessionsAsync(coordinator);

        if (_options.CreateSession is { } created)
            return await FindOrCreateSessionAsync(coordinator, voiceSessions, created);

        if (voiceSessions.Count == 0)
            throw new InvalidOperationException($"{Name}: the server has no voice sessions");

        if (_options.Session == null)
            return voiceSessions[0];

        return voiceSessions.FirstOrDefault(session => session.Id.ToString() == _options.Session)
               ?? voiceSessions.FirstOrDefault(session =>
                   string.Equals(session.Name, _options.Session, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(
                   $"{Name}: no voice session \"{_options.Session}\". Available: " +
                   string.Join(", ", voiceSessions.Select(session => $"{session.Id} \"{session.Name}\"")));
    }

    private async Task<List<HybridSessionModel>> GetVoiceSessionsAsync(ICoordinatorSession coordinator)
    {
        var (result, (sessions, _)) = await coordinator.GetAllSessions();

        if (!result.IsSuccess || sessions == null)
            throw new InvalidOperationException($"{Name}: failed to get the session list: {result}");

        return sessions.Values.OfType<HybridSessionModel>().ToList();
    }

    /// <summary>
    /// The session of --create-session: the first bot creates it when the server has none of that
    /// name, the others wait for it to appear.
    /// </summary>
    private async Task<HybridSessionModel> FindOrCreateSessionAsync(ICoordinatorSession coordinator,
        List<HybridSessionModel> voiceSessions, string name)
    {
        const int attempts = 20;
        var interval = TimeSpan.FromMilliseconds(250);

        for (var attempt = 0; ; attempt++)
        {
            if (voiceSessions.FirstOrDefault(session =>
                    string.Equals(session.Name, name, StringComparison.OrdinalIgnoreCase)) is { } found)
                return found;

            if (attempt == 0 && _index == 0)
            {
                var result = await coordinator.CreateSession(new NewSessionModel(name, coordinator.GetCurrentUser().Id,
                    new NewHybridSessionOptions(WebRTCEngine.Mediasoup, Shared.Validation.Limits.SessionCapacityMax)));

                if (!(result.IsSuccess || result.Error == ErrorCode.NameTaken))
                    throw new InvalidOperationException($"{Name}: failed to create the session \"{name}\": {result}");

                Log($"created the session \"{name}\"");
            }
            else if (attempt >= attempts)
            {
                throw new InvalidOperationException($"{Name}: the session \"{name}\" did not appear");
            }
            else
            {
                await Task.Delay(interval);
            }

            voiceSessions = await GetVoiceSessionsAsync(coordinator);
        }
    }

    private string Describe(AudioInput input) => input switch
    {
        PcmAudioInput => $"PCM of the player, {_options.Play} once",
        FileAudioInput file => $"file {file.PreparedPcmPath}",
        ToneAudioInput tone => $"a {tone.Frequency} Hz tone",
        _ => input.ToString()
    };

    // Whether this bot is counted in the stats as connected, joined, speaking and sharing
    private bool _isCounted;
    private bool _isJoinCounted;
    private bool _isVoiceCounted;
    private bool _isScreenCounted;

    private void CountVoice(bool isStarted)
    {
        if (_isVoiceCounted == isStarted)
            return;

        _isVoiceCounted = isStarted;

        if (isStarted)
            _stats.VoiceStarted();
        else
            _stats.VoiceStopped();
    }

    private void CountScreen(bool isShared)
    {
        if (_isScreenCounted == isShared)
            return;

        _isScreenCounted = isShared;
        _stats.ScreenShared(isShared);
    }

    // The producers go with the transport, so leaving stops the voice and the screen as well
    private void CountLeft()
    {
        CountVoice(false);
        CountScreen(false);

        if (!_isJoinCounted)
            return;

        _isJoinCounted = false;
        _stats.Left();
    }

    private void Log(string message)
    {
        // Quiet bots still report what went wrong, only their progress is dropped
        if (!_options.Quiet || message.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("error", StringComparison.OrdinalIgnoreCase))
            LogBotMessage(Name, message);
    }

    // The bot reports progress as free text, it is a console tool
    [LoggerMessage(LogLevel.Information, "[{Bot}] {Message}")]
    private partial void LogBotMessage(string bot, string message);

    private sealed class ReceivedVideo
    {
        public int Count;
        public int Width;
        public int Height;
        public readonly List<double> Latencies = [];
    }
}
