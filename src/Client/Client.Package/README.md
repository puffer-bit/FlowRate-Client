# FlowRate client libraries

The libraries of the [FlowRate](https://github.com/puffer-bit/FlowRate-Client) desktop client, without
its interface, for other hosts such as bots. A host connects to a FlowRate server as a regular user:
it logs in, joins hybrid sessions (voice and video), talks, listens and shares screens over libwebrtc, and reads
and writes chats.

## Packages

| Package | What it is |
|---|---|
| `FlowRate.Client` | All of the below in one reference. |
| `FlowRate.Shared.Core` | The protocol shared with the server: messages, models, permissions, validation. |
| `FlowRate.Client.Platform` | Operating-system helpers: native environment variables, the platform name. |
| `FlowRate.Client.Core` | Domain models, settings, media primitives. |
| `FlowRate.Client.Application` | Coordinator and session workflows; the ports a host implements. |
| `FlowRate.Client.WebSockets` | The WebSocket connection. |
| `FlowRate.Client.Api` | The server API over the protocol. |
| `FlowRate.Client.Hosting` | The entry point of a host: `AddFlowRateClient`, its state in memory or a folder, login with a saved device, certificate policy, staying online. |
| `FlowRate.Client.Hybrid` | Hybrid sessions for a host: `AddFlowRateHybrid`, `JoinHybridSessionAsync`, a voice from PCM, the voice and the screen sound of each participant, screens and cameras, pictures the host encodes itself. Needs no GStreamer. See [Hybrid sessions](#hybrid-sessions). |
| `FlowRate.Client.WebRTC` | WebRTC negotiation shared by the transports. |
| `FlowRate.Client.LibWebRTC` | The libwebrtc transport, with the native library for linux-x64, win-x64 and osx-arm64. |
| `FlowRate.Client.GStreamer` | Audio and video through GStreamer: `AddGStreamerMedia` for the hybrid sessions, `AudioPlayer`, `VideoPlayer`, `GStreamerRuntime`. |
| `FlowRate.Client.Images` | Images through SkiaSharp: compressing and the reduced copy for sending, avatars. See [Images](#images). Not part of `FlowRate.Client`. |
| `FlowRate.Client.GStreamer.Runtime.<rid>` | The GStreamer runtime of the client for linux-x64, win-x64 or osx-arm64, put next to the executable. Not part of `FlowRate.Client`. |

A chat-only host needs `FlowRate.Client.Hosting` alone. A host with voice takes `FlowRate.Client`, or
`FlowRate.Client.Hybrid` alone when it brings its own media, such as ffmpeg (see [Your own media](#your-own-media));
the GStreamer of the client also needs its runtime package.

## Requirements

- .NET 10.
- A GStreamer runtime for `FlowRate.Client.GStreamer`, if the host uses it. It is loaded once, by the first of
  `AddGStreamerMedia` at the first join, `AudioPlayer` or `VideoPlayer`; `GStreamerRuntime.Load()` loads it
  earlier, to learn at the start that it is missing (`Failure` tells why). Either the one the client ships:
  reference `FlowRate.Client.GStreamer.Runtime.<rid>` for each RID the host runs on (its version is that of
  GStreamer, see its README). Or the GStreamer installed on the system, with
  `GStreamerRuntime.Load(useInstalledRuntime: true)` or `AddGStreamerMedia(options => options.UsesInstalledRuntime = true)`:
  the client ships 1.28, older versions are not tested.
- A folder for the state of the host, see [State](#state), unless it keeps the state itself.
- The host passes what the libraries do not decide themselves: its name to `AddFlowRateClient`,
  `GStreamerSettings`, and its own logging through `Microsoft.Extensions.Logging`.

## Connecting

```csharp
var services = new ServiceCollection()
    .AddLogging(builder => builder.AddConsole())
    .AddFlowRateClient(options =>
    {
        options.DeviceName = "Music bot";
        options.StateDirectory = "/data";
    })
    .BuildServiceProvider();

var factory = services.GetRequiredService<FlowRateClientFactory>();
await using var client = await factory.CreateAsync(new FlowRateServer("flowrate.example.org", 26666));
client.Stopped += state => Console.Error.WriteLine($"Stopped: {state}");

// The login code is needed once: the device it adds is saved in /data and used from then on
var code = Environment.GetEnvironmentVariable("FLOWRATE_BOT_CODE");
var state = await client.ConnectAsync(code != null ? new LoginCodeLoginPlan(code) : null);
if (state != CoordinatorState.Connected)
    return 1;

// Chats, users and voice: client.Session
```

- **Login.** `ConnectAsync` logs in as the device saved for the profile (`FlowRateServer.Profile`, by default
  the address and the port). Without one, or once the server ends it, it uses the login it is given: a login
  code of a bot or a person from the control panel, a recovery phrase, or a username with
  `Session.LoginPrompt`. The device and its key are kept in the state of the host, never in a keyring.
- **Certificate.** A certificate the system verifies is accepted. Another one, such as the self-signed
  certificate of a server, goes by `FlowRateServer.Certificate`: `TrustOnFirstUse` (the default) trusts the first
  one and refuses a different one later, `Pinned(fingerprint)` trusts only the fingerprint the server logs at
  start, `SystemOnly` trusts none.
- **Staying online.** A server that does not answer is tried again with growing pauses, at the first connect
  too. A lost connection comes back on its own, and so does a server restarting or updating. `Stopped` tells
  when the client gives up, in a state only its owner can fix: a ban, an ended device, a refused certificate, a
  protocol one side must update to; or `Disconnected`, the server was turned off. What then is up to the bot:
  exit and let the container restart it, or wait and connect a new client from the factory, as the saved device
  needs no login. `Session.ServerRestart` warns of a restart or shutdown beforehand. `Stopped` is not raised
  after `DisconnectAsync` or `LogoutAsync`; cancelling `ConnectAsync` returns at once.

### In a worker

A bot made with `dotnet new worker` (Generic Host, `Microsoft.Extensions.Hosting`) gets its logging, configuration
and a clean stop on `docker stop` from the host:

```csharp
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddFlowRateClient(options =>
{
    options.DeviceName = "Moderator";
    options.StateDirectory = "/data";
});
builder.Services.AddHostedService<ModeratorBot>();
await builder.Build().RunAsync();

sealed class ModeratorBot(FlowRateClientFactory factory, IConfiguration configuration,
    IHostApplicationLifetime application) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var client = await factory.CreateAsync(new FlowRateServer("flowrate.example.org", 26666));

        // Banned, device ended, server turned off: exit, and the restart policy of the container starts it again
        client.Stopped += _ => application.StopApplication();

        var code = configuration["FLOWRATE_BOT_CODE"];
        var state = await client.ConnectAsync(code != null ? new LoginCodeLoginPlan(code) : null, stoppingToken);
        if (state != CoordinatorState.Connected)
        {
            application.StopApplication();
            return;
        }

        client.Session.TextMessageAdded += (chatId, message) => { /* ... */ };

        // Until docker stop: then the client disconnects as it is disposed
        await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
```

With `restart: unless-stopped` in Compose, a bot that exited on `Stopped` is started again until the server is
back; one that keeps being refused, such as a banned one, keeps restarting, and its log tells why.

## State

A host remembers two things between starts: the device it logs in as, with its key, and the certificates it
trusted. Where they go is up to it:

- **Memory**, without `StateDirectory`. Gone with the process: each start logs in again and adds a new device to
  the account, and trust on first use trusts the server anew. For trying things out; the log warns about it.
- **A folder**, with `StateDirectory`: `secrets.json` and `certificates.json`, readable by the owner only and
  replaced whole on each change. The folder must outlive the process, a volume in a container, and stay private:
  whoever reads `secrets.json` may log in as the account.
- **Storage of its own**, such as its database or the secrets of Kubernetes: the host registers an `ISecretVault`
  (the device and its key) and an `ITrustedCertificatesRepository`, before or after `AddFlowRateClient`, and
  they are used in place of the two above.

```csharp
services.AddSingleton<ISecretVault, MyDatabaseVault>()
    .AddSingleton<ITrustedCertificatesRepository, MyDatabaseCertificates>()
    .AddFlowRateClient(options => options.DeviceName = "Music bot");
```

The data of the bot itself, such as a moderation log, is its own to keep: the packages store nothing but the device
and the trusted certificates.

## Chat and moderation

Everything goes through `client.Session`. A request answers a `RequestResult`: `IsSuccess`, or `Error` with
the `ErrorCode` the server refused it with. A refusal as a whole (`IsRejected`: missing permissions, too many
requests, a frozen account) also raises `Session.RequestRejected`, so a bot may log those in one place.

```csharp
var session = client.Session;
var me = session.GetCurrentUser().Id;

session.TextMessageAdded += (chatId, message) => _ = CheckAsync(chatId, message);

async Task CheckAsync(int chatId, ChatMessageModel message)
{
    if (message.SenderUserId == me || message.TextContent?.Text is not { } text || !IsSpam(text))
        return;

    var deleted = await session.DeleteChatMessage(chatId, message.Id);
    if (!deleted.IsSuccess)
        Console.Error.WriteLine($"Not deleted: {deleted.Error}");

    // Read-only for ten minutes; the server lifts the freeze itself
    await session.SetUserFrozen(message.SenderUserId, true, DateTimeOffset.UtcNow.AddMinutes(10));
}
```

- **Messages.** `TextMessageAdded` comes for every chat the bot may see, open or not, its own messages included
  (`ChatMessageModel.IsMine`); `TextMessageEdited` for a changed text, reaction or pin; `TextMessageDeleted` for a
  deletion. The events are raised on the socket thread: a handler that awaits a request starts it and returns, as
  above. A handler that throws is logged and leaves the connection and the other handlers be; an exception after
  the first `await` of a started task is the bot's to catch and log, the SDK never sees it. Older messages: `RequestChatHistoryPage`. Writing: `SendChatMessage`, a `NewChatMessage`
  with `TextContent = ChatTextContent.FromUserInput(text)`.
- **While away.** After a reconnect the same events bring what changed while the connection was away: messages
  sent, edited and deleted in the meantime, so nothing slips past the bot. What was there before the first login
  is not raised; a chat that appeared while away starts from the reconnect. A chat that changed too much to list
  goes on from where it is, with a warning in the log.
- **Moderation.** `DeleteChatMessage` deletes a message; `SetUserFrozen(userId, true, until)` makes a user
  read-only, until `until` or until `SetUserFrozen(userId, false)`; `BanUser(userId, BanKind.Account, reason,
  expiresAt)` disconnects the user and keeps them out, for good when `expiresAt` is null, and `BanKind.Ip` bans
  their address instead; `UnbanUser` and `RevokeBan` lift bans, `GetBans` lists them; `KickFromHybridSession`
  takes a user out of a voice session. Users: `GetUser`, `GetAllUsers`, `UserUpdated`
  (`UserModel.State`, `UserModel.FrozenUntil`).
- **Permissions.** A bot may do what its roles allow, as anyone: give it a role in the control panel or the
  client. Deleting others' messages takes `ManageMessages`; freezing, banning and deleting users take
  `BanMembers`; kicking from voice takes `KickMembers`. Against a user, and against the author of a message in a
  server channel, the role of the bot must also rank above every role of theirs: put it high, below the owner's.
  `Session.Permissions` and `PermissionsChanged` tell the bot what it may do now.

## Images

An image of a message is sent with a reduced copy and its size, which the chat shows before the image loads.
`FlowRate.Client.Images` makes the copy as the desktop client does, through SkiaSharp:

```csharp
services.AddFlowRateClient(options => options.StateDirectory = "/data")
    .AddFlowRateImages();

// Compressed and without metadata, as the server asks of the client; null when it is not an image
var policy = client.Session.CoordinatorModel?.ImagePolicy ?? ImageCompressionPolicy.Default;
var source = new ChatMediaSource("cat.png", new FileInfo(path).Length, () => Task.FromResult<Stream>(File.OpenRead(path)));
var prepared = await provider.GetRequiredService<IImagePreparer>()
    .PrepareAsync(source, new ImagePreparation(Compress: true, StripMetadata: true, policy));
if (prepared?.Content is { } content)
    source = new ChatMediaSource(prepared.FileName, content.Length, () => Task.FromResult<Stream>(new MemoryStream(content)));

var uploader = provider.GetRequiredService<IChatMediaUploader>();
var state = new ChatImageUploadState();

if (await uploader.UploadImageAsync(client.Session, chatId, source, state) == ChatMediaUploadResult.NoError)
    await client.Session.SendChatMessage(new NewChatMessage
    {
        ChatId = chatId, SenderUserId = client.Session.GetCurrentUser().Id, SentTime = DateTimeOffset.UtcNow,
        Images = [state.Image!]
    });
```

An avatar of the bot, cut square and encoded as the client does; an animated GIF or WebP goes as it is:

```csharp
var (avatar, rejection) = await SkiaAvatars.PrepareAsync(() => Task.FromResult<Stream>(File.OpenRead("avatar.png")));
if (avatar != null)
    await client.Session.SetAvatar(avatar.Content, avatar.MimeType);
```

SkiaSharp brings its native library. On Linux it needs fontconfig and FreeType, which the .NET runtime images lack:
`apt-get install -y libfontconfig1 libfreetype6` in the image of the bot. Without the package a file goes as a
file: `UploadFileAsync` and `NewChatMessage.Files`, shown for download rather than in the chat.

## Hybrid sessions

A hybrid session is what the client calls "Voice and video": people talk, show their screens and watch those of
others. A host joins one as a participant like any other, through `FlowRate.Client.Hybrid`:

```csharp
services.AddFlowRateClient(options => options.StateDirectory = "/data")
    .AddFlowRateHybrid()
    .AddGStreamerMedia();       // optional, see Media engine

// ... connected as above
await using var voice = await client.JoinHybridSessionAsync("Music");
voice.Closed += closed => Console.Error.WriteLine($"Out of the session: {closed.Reason}");

var pcm = new PcmAudioInput();
await voice.StartVoiceAsync(pcm);

var player = new AudioPlayer(pcm);
await player.PlayAsync("https://radio.example.org/stream.ogg");
```

- **Joining.** `JoinHybridSessionAsync` takes the name of the session in any case, or its id;
  `GetHybridSessionsAsync` lists them. It returns once the server let the bot in; the transport connects after,
  and `WaitUntilReadyAsync` waits for it. A refusal throws `HybridSessionJoinException` with the `ErrorCode`:
  `SessionFull`, `SFUUnavailable`, missing `JoinSessions`. A host without `FlowRateClient` joins over its own
  `ICoordinatorSession` with the `HybridSessions` service. `HybridSessionConnection` itself lives in
  `FlowRate.Client.Application` (namespace `Client.Application.Sessions.Hybrid`): a host that makes its session
  itself wraps it with the constructor and calls `JoinAsync`, as the desktop client does.
- **What it keeps.** The connection keeps what it was asked for: the voice, the mute, the silenced voices
  (`SetSoundMutedAsync`), being away (`SetAfkAsync`), the screen, the camera and the screens and cameras to watch.
  Asked before the transport is up, or while the host of a session with approval has not let the bot in yet
  (`IsAdmitted`, `AdmissionChanged`), they wait for it. After a lost transport, a replaced SFU node or a change of
  the media settings of the session, they come back on their own.
- **The end.** `Closed` tells why the connection ended, once: `Kicked` (with who and why), `MovedOut` (into
  `TargetSessionId`, which takes a new join), `Rejected`, `Deleted`, `Failed`, `ClientStopped`, or `Left` after
  `LeaveAsync`. Disposing leaves the session.
- **Events** come on any thread: `ParticipantJoined`, `ParticipantLeft` and `Participants`, `SpeakingChanged`,
  `ScreenShareChanged`, `CameraChanged`, `StateChanged` of the transport, `MediaFailed` with the answer of the
  server when our voice, screen or camera did not start (asked just now or brought back after a reconnect),
  `MediaApplied` once our media is in step with what was asked, `ErrorOccurred` for anything that failed by itself.
  A handler that throws is logged.
- **Speakers.** The voices are mixed and dropped by default: a bot has no speakers.
  `AddFlowRateHybrid(options => options.PlaysAudio = true)` plays them on the default output device; it needs
  `AddGStreamerMedia`.
- **Media engine.** Without one, a host talks and listens in PCM, sends pictures it encodes itself and receives them
  encoded; `AudioPlayer` and `VideoPlayer` work too, they only need GStreamer loaded. `AddGStreamerMedia` of
  `FlowRate.Client.GStreamer` adds sound devices, monitors, windows and cameras, `RawVideoInput`, decoded pictures
  (`ScreenFrameReady`, `CameraFrameReady`) and the processing of a microphone. A host with an engine of its own
  registers an `IHybridMediaEngine` instead.

### The voice

`StartVoiceAsync` takes any `AudioInput`, and replaces the voice sent before:

- `PcmAudioInput`: sound the host writes itself, 16-bit at 48 kHz, mono or stereo interleaved (mixed down: the
  voice is mono). It goes out in pieces of 10 ms paced by the clock; a gap goes out as silence. `WriteAsync` waits
  while the buffer is full (200 ms by default), so a source faster than real time is held to it. `Drained` tells
  when everything written went out. Text to speech, a synthesizer, ffmpeg piped in: anything that makes samples.
- `AudioPlayer` of `FlowRate.Client.GStreamer` writes into one: a file or a stream, by path or URI (http, https),
  whatever GStreamer decodes, once, decoded as it plays. `Pause`, `Resume`, `Stop`, `Volume`. A queue of tracks is a
  loop of `PlayAsync`.
- `ToneAudioInput`, `FileAudioInput` (prepared by `FileAudioSource.PrepareAsync`, played in a loop), and
  `DeviceAudioInput` for a capture device.

`HybridVoiceOptions` sets the volume, starts muted, and turns on the processing of the desktop client (noise
suppression, gain, the voice gate) for a device, a file or a tone; it is off by default, and PCM is never
processed. `SetMicrophoneMutedAsync` mutes and tells the others. `ChangeVoiceAsync` replaces the input and keeps the
mute: a capture device another replaces is switched on the running voice, without stopping it. Without the `Speak`
permission in the session the voice waits and starts once it is granted; taken away while it runs, it goes muted.

### Hearing

```csharp
voice.VoiceAudioReceived += (userId, samples, sampleRate, channels) => recorder.Write(userId, samples.ToArray());
voice.ScreenAudioReceived += (userId, samples, sampleRate, channels) => screens.Write(userId, samples.ToArray());
if (!voice.SetAudioReceiving(true))
    Console.Error.WriteLine("This libwebrtc cannot hand the voices out");
```

`VoiceAudioReceived` brings the voice of each participant on its own, 10 ms at a time, as it arrives and before its
playback volume: for recording, transcription or an assistant that listens. `ScreenAudioReceived` brings the sound
of each screen the bot watches, in stereo, apart from the voices. Both are decoded by libwebrtc, with or without a
media engine, and raised on the audio thread that mixes the voices for the playback: copy the samples and hand them
to a queue, never block or write a file there, or every voice stutters.

A bot receives no voices and no cameras of the others until it asks: `SetAudioReceiving(true)` also asks the server
for the voices (and `false` gives them up), and `SetMediaReceivingAsync(voices, cameras)` chooses both, after which
`SetAudioReceiving` only starts and stops the events. What is asked is kept over reconnects. While a bot receives any
media of the session (a voice, a camera, or a screen or its sound it watches), the server shows a recording mark next
to it to everyone, which the bot cannot hide; a bot that only speaks or shows something has none.

### Screens

`StartScreenShareAsync(input, settings, sound)` shows a screen: `MonitorVideoInput`, `WindowVideoInput`,
`TestPatternVideoInput` (a moving picture drawn by the client), or a `RawVideoInput` (see below). The sound of a
screen is a track of its own, in stereo at 128 kbps where the voice is mono: an application captured by the system,
a `ToneAudioInput`, a looped `FileAudioInput`, or a `PcmAudioInput` the host writes, stereo kept. It is heard by
those who watch the screen. `SetScreenWatchAsync(userId, true)` watches the screen of one user, `WatchesAllScreens`
every screen now and later; their pictures come through `ScreenFrameReady`, decoded by the media engine, and
`EncodedScreenFrameReceived`, as they came (see [Your own media](#your-own-media)).

`StartCameraAsync(input, settings)` sends a camera, shown in the tile of the bot: a `CameraVideoInput` of a capture
device, or a `RawVideoInput`. Another input given while it runs switches to it, `StopCameraAsync` ends it. The
cameras of the others come once asked for with `SetMediaReceivingAsync(voices, cameras: true)`; each is then watched
by default and comes through `CameraFrameReady` and `EncodedCameraFrameReceived`, and `SetCameraWatch(userId, false)`
leaves one out. The pictures are decoded only while a handler of `ScreenFrameReady`
or `CameraFrameReady` is there; our own screen and camera come back through them too. A camera has no sound: the
sound of a video shown as a camera goes as
the voice.

### Pictures of the host

```csharp
var picture = new RawVideoInput(1280, 720, framerate: 30);           // Bgra by default, Rgba or I420
await voice.StartScreenShareAsync(picture, new ScreenShareSettings { Framerate = 30 });
picture.WriteFrame(pixels);                                           // 1280 * 720 * 4 bytes, tightly packed
```

`RawVideoInput` takes pictures the host draws or decodes itself, and is shown as a screen or as a camera, scaled and
encoded to the height and the bitrate of the session. It is sent `Framerate` times a second, paced by the clock: a
host that is late leaves the last picture on, one that is early replaces a picture nobody took yet. `WriteFrame`
never waits, for a host that draws on its own clock; `WriteFrameAsync` waits until the picture before was taken,
for one that decodes faster than real time. It is black until the first picture.

`VideoPlayer` of `FlowRate.Client.GStreamer` plays a video file or stream once, by path or URI, whatever GStreamer
decodes: the picture into a `RawVideoInput`, scaled to its size with black borders, and the sound into a
`PcmAudioInput`, both in real time. `Pause`, `Resume`, `Stop`, `Volume`; a queue of videos is a loop of `PlayAsync`.

```csharp
var picture = new RawVideoInput(1280, 720);
var sound = new PcmAudioInput(channels: 2);
using var player = new VideoPlayer(picture, sound);
await voice.StartScreenShareAsync(picture, new ScreenShareSettings(), sound);
await player.PlayAsync("https://example.com/clip.mp4");
```

A `RawVideoInput` needs `AddGStreamerMedia` and the GStreamer runtime of the desktop; Android and the browser refuse
it as unsupported media.

### Your own media

A host can run its own media engine, such as ffmpeg, with no GStreamer at all: it encodes what it sends and decodes
what it receives.

```csharp
// Sending: the session decides the codec; start the encoder when the input starts, again after a reconnect
var picture = new EncodedVideoInput();
picture.Started += format => encoder.Start(format.Codec, format.MaxHeight, format.Framerate, format.BitrateKbps);
picture.Stopped += () => encoder.Stop();
picture.KeyFrameRequested += () => encoder.ForceKeyFrame();
picture.BitrateChanged += kbps => encoder.SetBitrate(kbps);
encoder.FrameEncoded += (data, isKeyFrame) => picture.WriteFrame(data, isKeyFrame);

var sound = new PcmAudioInput(channels: 2);                              // ffmpeg -f s16le -ar 48000 -ac 2
await voice.StartScreenShareAsync(picture, new ScreenShareSettings { MaxHeight = 720, Framerate = 30 }, sound);

// Receiving: the pictures as they came, the sound decoded
voice.WatchesAllScreens = true;
voice.EncodedScreenFrameReceived += (userId, packet) => decoders[userId].Decode(packet.Codec, packet.Data.ToArray(),
    packet.IsKeyFrame);
voice.ScreenAudioReceived += (userId, samples, rate, channels) => mixers[userId].Write(samples.ToArray());
voice.SetAudioReceiving(true);
voice.RequestScreenKeyFrame(userId);                                     // a decoder that starts
```

- **Codecs.** `EncodedVideoFormat.Codec` is the one of the media settings of the session: `H264` as an Annex B
  access unit with its parameter sets before every keyframe, `VP8` as a whole frame, `AV1` as a temporal unit of
  OBUs. The received pictures come in the same forms, with their codec.
- **Sending.** The first picture after `Started` has to be a keyframe; `WriteFrame` drops the ones before and
  returns false, as it does while nothing sends the input. Answer `KeyFrameRequested` soon, a viewer who joined sees
  nothing until then, and follow `BitrateChanged`, or the pictures wait in the queue of the network. An
  `EncodedVideoInput` is a screen or a camera, one at a time.
- **Receiving.** `EncodedScreenFrameReceived` and `EncodedCameraFrameReceived` are raised on the thread that delivers
  the pictures: copy the data and hand it on, do not decode there. A decoder starts at a keyframe:
  `RequestScreenKeyFrame` and `RequestCameraKeyFrame` ask for one.
- **Sound.** It goes as PCM both ways: libwebrtc encodes and decodes Opus. Decode a file with ffmpeg into a
  `PcmAudioInput`, mono or stereo at 48 kHz.

What the connection does not cover, such as the volume of each participant, is on `Session`, the `IHybridSession`
underneath; what is started there is not brought back after a reconnect.

## Versions

The packages share one version, separate from the version of the desktop client. While the protocol
is 4, the versions are 0.x and a minor version may change the API.
