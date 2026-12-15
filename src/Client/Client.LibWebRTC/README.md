# Client.LibWebRTC

The media of hybrid sessions (voices, screens, cameras) over libwebrtc, the WebRTC engine of Chrome: ICE, DTLS-SRTP, the jitter
buffer (NetEq), codecs and the estimate of the network. GStreamer captures, processes and plays
all desktop audio; Android keeps its platform audio processing. It is the only transport on every
platform. On the desktop it also carries the screens, shown and watched, with their sound;
Android watches them only, decoded by libwebrtc itself (see below).

## Layout

| Path | Role |
|---|---|
| `Transport/LibWebRTCTransport*.cs` | `IWebRTCTransport` of every platform: the inbound tracks and volumes (main file), the sending tracks (`.Outbound`), the offer/answer rounds over the sections (`.Negotiation`, `.Slot`), the statistics and the speaking indicator (`.Stats`) |
| `Transport/SendSections.cs` | The sections we send in: codecs, FEC/DTX, bitrates, transport-cc, RTX |
| `Transport/SpeakingDetector.cs` | Who speaks, from the audio levels of the readings |
| `Transport/StatsSchedule.cs` | How often the statistics are read, and which readings carry the counters and the entries |
| `Transport/LocalDtlsParameters.cs` | Our fingerprint and DTLS role from the answer of libwebrtc |
| `Transport/IMediaPeer.cs` | What a platform gives it: one peer connection that answers the offer of the SFU |
| `Transport/IncomingVideoStream.cs` | One screen we watch: its encoded pictures go to a decoder of `IVideoMedia`, its keyframe requests back to the sender |
| `Transport/OutgoingSound.cs` | The sound of the screen we show: captured by `IAudioMedia`, pushed into libwebrtc 10 ms at a time |
| `Transport/OutgoingVideo.cs` | The screen we show: the capture of `IVideoMedia` encodes it, libwebrtc sends it and asks for keyframes and the bitrate |
| `Native/` | The peer of the desktop: `flowrate_webrtc.h`, a C interface over the C++ one of [webrtc-sdk/libwebrtc](https://github.com/webrtc-sdk/libwebrtc), the classes behind it (see [Native sources](#native-sources)), and the P/Invoke bindings |
| `Build/` | The scripts that build libwebrtc with that interface into one library, the committed libraries (`prebuilt/<rid>/`) and `LibWebRTCRuntime.targets`, which copies them next to the executable |
| `Client.Avalonia.Android/Platform/Media/WebRTC/AndroidMediaPeer.cs` | The peer of Android, over the Java bindings of libwebrtc (`MediaPeer.java`) |

The SFU is described as a remote peer (`Client.WebRTC/Sdp`), and one connection carries rounds of both
sides (protocol 4). What we receive the SFU offers: libwebrtc answers (`fr_peer_negotiate`). What we start
to send we offer: libwebrtc adds a section per start and makes the offer (`fr_peer_offer`), the transport
reads it back (`LocalOffer`) and tells the server each new stream as it is (`OutboundOffer`: mid, SSRCs,
codecs with their payload types, header extensions), the SFU makes its producer of exactly that and
picks the codec, and the transport writes the answer of the SFU from it (`fr_peer_answer`). The streams
keep the SSRCs and payload types of libwebrtc, so nothing of the local description is rewritten. Rounds
take turns: one we offer waits for the round that runs, and goes before a round of the SFU asked for
meanwhile. A send the server refuses is answered inactive and its section stays, emptied. The format
parameters of the sections we send in set FEC, DTX and the 64 kbit/s of the voice.

## Screens

libwebrtc carries the screens and codes none of them: `IVideoMedia` captures, encodes and decodes them,
on the GPU. Both video codec factories of libwebrtc are
replaced (`Native/flowrate_video.h`, put in place by `Build/patches/flowrate_target.patch`), which
also leaves the software codecs of WebRTC out of the library.

### Watched

libwebrtc receives the screens we watch: the transport, the jitter buffer, the retransmissions and the
keyframe requests. It does not decode them. Its video decoders are replaced by ones that pass the
pictures through (`Native/flowrate_video_decoder.cc`, put in place by `Build/patches/flowrate_target.patch`):
each hands its encoded picture to `fr_set_video_receiver`, and gives libwebrtc a blank 2×2 picture back
so that it keeps its timing. The pictures go to the decoders of `IVideoMedia`, which decode on the
GPU. libwebrtc only hands on pictures it could decode, so a
stream starts at a keyframe and has no gaps. A decoder that needs a keyframe anyway asks for it through
`fr_video_request_keyframe`: the next picture returns `WEBRTC_VIDEO_CODEC_OK_REQUEST_KEYFRAME`, and
libwebrtc sends a PLI. The pictures are told apart by the SSRC of their packets, which the SFU gives
each consumer of its own. For the statistics of the media each decoder also times its pictures: from
the first packet of one to it leaving libwebrtc, and the handing over itself
(`fr_video_take_receive_stats`, by SSRC).

On Android the Java libwebrtc decodes the screens itself, with MediaCodec where the device can
(`DefaultVideoDecoderFactory` without an EGL context, so the pictures come into memory). `MediaPeer.java`
hands each picture out as I420 planes, `AndroidMediaPeer` wraps them in a `MemoryYuvVideoFrame` that
gives them back with its last reference, and the transport (`isVideoDecodedByPeer`) passes them on by
the mid of their section. `Views/PictureView` of Android draws them with a Skia shader.

### Shown

The capture pushes its encoded pictures into an `fr_video_source`, which hands each to libwebrtc as
the native buffer of a frame. libwebrtc carries it to the encoder of the stream as it would carry a
texture, and that encoder sends the picture as it is: libwebrtc packetizes, paces and resends it. What
libwebrtc wants of an encoder goes back to the capture: a keyframe when the frame it asked to be one is
not, and the bitrate of its estimate (`SetRates`), which `OutgoingVideo` passes on when it moved by a
tenth. For the statistics the source counts the pictures pushed and the time each waited for the
encoder (`fr_video_source_take_stats`); a library built before these returns null timings
(`NativeTimings.IsAvailable`). The estimate starts at the bitrate the user set, never goes above it and goes down on loss: the
section carries them as `x-google-start-bitrate` and `x-google-max-bitrate`.

So that libwebrtc sends every picture it gets, the encoder says it keeps to the bitrate itself (a
trusted rate controller) and takes native frames, the sender degrades nothing, and its frame rate is
the one of the setting (144 goes through). The track is not marked as a screen: libwebrtc would then
repeat the last frame of a still screen, which an encoder that only passes pictures on cannot do. A
picture it gives again is dropped.

Session media settings are applied by replacing tracks inside the existing transport. The server
recreates paused screen producers and consumers when their settings changed, including buffering
settings. Screen tiles retain their last frame and expanded state while replacement tracks start;
switching codecs can briefly pause the picture until a new keyframe arrives.

An emptied section is reused only for a track with the same codec and NACK setting.
libwebrtc can keep the previous answer's feedback when generating the next one: reusing a section
that negotiated NACK off for a track with NACK on leaves the receive stream's NACK history at zero,
even though the new remote offer contains `a=rtcp-fb:102 nack`. A section with compatible feedback
can be reused; incompatible historical sections remain inactive.
The native negotiation regression check replaces disabled and enabled tracks on the production
transport, verifies the actual answers, and verifies compatible sections do not grow indefinitely:

```bash
dotnet run --project src/Client/Client.Media.SmokeChecks -- --video-negotiation
```

This section selection fix is managed code and applies on both desktop platforms without a native
ABI change. The viewer needs the updated client to apply it.

Lost packets are resent as RTX, on the RTX payload type and SSRC of our offer (its group FID), which the
producer takes over; without them the SFU answers without NACK. Where the SFU reads the transport-wide sequence number (it says so with each outbound track),
every section we send in carries it, and libwebrtc estimates the bandwidth by the delays of its
transport-cc feedback; an SFU that reads none is offered none, as libwebrtc would take the missing
feedback for a network that delivers nothing. The first round is offered on behalf of the SFU, with
audio sections that carry no header extensions; libwebrtc remembers that negotiation and would offer
every later audio section without them, the voice without transport-cc. The field trial
`WebRTC-HeaderExtensionNegotiateMemory/Disabled/` keeps it offering them: with feedback on the voice,
the estimate is known before a screen starts, and a screen reaches its bitrate in 4-5 s instead of
45-60 s. One that starts in the very round of the microphone used to be probed
while only the voice was allocated, at twice its bitrate, and the result of that probe replaced the
start bitrate: the field trial `WebRTC-Bwe-ProbingConfiguration/abort_further:true/` stops that probe.
The same trial skips a probe when the estimate already exceeds its maximum: otherwise the default
5 Mbit/s probe limit can lower an estimate that is already higher, even on a fast connection.

A received picture goes to the decoder as soon as it is whole (`WebRTC-ForcePlayoutDelay` of 0): the
timing of libwebrtc held pictures 10-20 ms longer on a clean network
and ran away to seconds on one that reorders packets. Every section the SFU sends in has a stream
(`a=msid`) of its own, so libwebrtc keeps no screen in step with a voice. The SPS of H.264 goes as the
encoder wrote it (`patches/flowrate_keep_sps.patch`). With all of it a screen arrives in 7 ms from
drawing to decoding on one machine, measured with the stamped test picture of
`Client.TestBot`.

The log of libwebrtc goes into the journal of the application through `fr_set_log`, as much of it as
the Logging and debug tab asks for, in a file of its own (`libwebrtc-*.txt`); on Android its libwebrtc
takes the level only when it starts. `FLOWRATE_WEBRTC_LOG=verbose|info|warning|error` prints it to
stderr besides, as the library has nothing else to print there.
`FLOWRATE_WEBRTC_FIELD_TRIALS=Name/Value/...` replaces the field trials of `fr_initialize`.

A screen that stops keeps its section, which goes on sending, nothing: the SFU only pauses its
producer, and the stream goes on with the next sequence number when it is back.

The sound of a shown screen is captured by `IAudioMedia` (GStreamer: the process loopback of Windows,
the streams of an application on PipeWire), cut into 10 ms and pushed into an `fr_audio_source` of its
own section (`Transport/OutgoingSound.cs`). libwebrtc encodes it as stereo Opus at 128 kbit/s without DTX;
nothing of the processing of the microphone touches it. The
microphone is processed by GStreamer (`MicrophoneProcessing`) before its own `fr_audio_source`, and
the samples of a custom source go to the senders past the processing of libwebrtc, so a screen that
starts or stops with sound changes nothing of the gain or echo cancellation of the microphone.
Also repeat with AGC and echo cancellation disabled: sharing must preserve these settings too.

The native source advertises H.264, VP8 and AV1 in both directions. AV1 is single-layer passthrough:
GStreamer provides the encoded OBU stream and libwebrtc packetizes it. Rebuild the Windows and Linux
prebuilt libraries after this change; older binaries advertise only H.264 and VP8. Check AV1 receive
negotiation with `Client.Media.SmokeChecks --video-negotiation` and encoding, requested keyframes,
decoding and GStreamer RTP round trips with `--video-buffers`. Android viewing uses the codecs its
Java libwebrtc decoder factory and device expose; Android does not originate screen shares.

## Native sources

The C interface stays plain C for P/Invoke; behind it each handle is one class with one job. Every
`Native/flowrate_*` file is built into the library (`Build/patches/flowrate_target.patch` lists them).

| File | Role |
|---|---|
| `flowrate_webrtc.h` | The C interface, and nothing else is exported |
| `flowrate_api.cc` | Its `extern "C"` functions: each hands its call to the object behind the handle |
| `flowrate_runtime.*` | `Runtime`: the field trials, the one factory of the process, the sender of WebRTC beneath one of the wrapper |
| `flowrate_logging.*` | The log of WebRTC to `fr_set_log` and, by `FLOWRATE_WEBRTC_LOG`, to stderr |
| `flowrate_callback_gate.h` | `CallbackGate`: lets callbacks of libwebrtc through until the peer or the source is closed |
| `flowrate_peer.*` | `Peer`: the rounds the SFU offers and the ones we offer (`Offer`, `Answer`), what each section sends (`AttachTransceiver`), the statistics |
| `flowrate_voices.*` | `Voices`: the voices a peer plays, their volumes and levels |
| `flowrate_audio.*` | The audio device without hardware, pulled by `fr_pull_playout` |
| `flowrate_audio_source.*` | `AudioSource`: a custom source, the microphone of a peer or the sound of a screen |
| `flowrate_video.*` | The video codec factories the patch puts in place of the built-in ones |
| `flowrate_video_encoder.*`, `flowrate_video_decoder.*` | The passthrough encoder and decoders, the decoders known by their SSRC |
| `flowrate_video_source.*`, `flowrate_encoded_frame.h` | `VideoSource`: encoded pictures carried as frames to the encoder of their stream |
| `flowrate_timing.h` | The durations of the statistics of the media |

## Building

The native library is built from source by hand and committed: `Build/prebuilt/<rid>/`. Neither CI nor
the publish scripts build it. How to build it, on Linux and on Windows, is in `Build/README.md`.

## Desktop audio

The desktop uses the existing GStreamer microphone processing and playback sink with libwebrtc's
codecs and network handling. No second GStreamer RTP jitter buffer or decoder is involved.

```text
GStreamer microphone -> RNNoise / webrtcdsp -> input gain -> voice gate -> 48 kHz mono S16 PCM
    -> custom libwebrtc source -> Opus -> network
network -> libwebrtc / NetEq / PLC -> decode and mix, including track volumes -> 48 kHz stereo S16 PCM
    -> GStreamer playback shaping -> webrtcechoprobe -> audio sink
```

- `IVoiceAudioDevice` is the media boundary. `GstVoiceAudioDevice` owns one playback pipeline and
  one processed microphone for all native peers. It shares the microphone frames between callers;
  the last caller to configure it controls its settings until released, then its predecessor resumes.
  Owner handoffs apply volume and voice-gate options in place, preserving the learned RNNoise state.
  Capture is rebuilt when the input, suppression mode, echo cancellation or automatic gain changes,
  and stops when the last microphone owner is released.
- Capture reuses `MicrophoneChain`, `MicrophoneProcessing`, `VoiceGate` and the same settings as the
  microphone test. The neural modes and speech detection use the bundled `audiornnoise` plugin.
  An older GStreamer runtime without it keeps the existing Moderate fallback.
- Playback and microphone DSP share a top-level GStreamer pipeline and clock. The existing echo
  probe sees the actual mixed playback, after shaping and per-track volume. The microphone names
  this probe only when echo cancellation is enabled. Native APM capture processing is bypassed.
- `Native/flowrate_audio.cc` implements a device without platform hardware. GStreamer's clocked
  sink requests each 10 ms block through `fr_pull_playout`; this calls `NeedMorePlayData`, retaining
  NetEq, packet-loss concealment and native mixing. The source queue holds at most two blocks.
  A playback stall rebases timestamps instead of replaying a burst of old PCM.
- Capture ends in 10 ms frames and a two-buffer, dropping appsink. A slow transport cannot build
  an unbounded capture backlog. Screen audio remains an independent custom source, without
  microphone processing.
- Speaking indicators use processed capture peaks and remote levels before playback volume.
  Voice-gate summaries come from the shared GStreamer gate.
- The native ABI is checked before initialization. An old DLL/SO without external audio support is
  rejected, and the session fails to start rather than opening a second audio device.
  The external audio bridge does not
  change Android's Java peer.

## Audio bridge checks

With the bundled GStreamer runtime and a matching native prebuilt, run:

```bash
dotnet run --project src/Client/Client.Media.SmokeChecks/Client.Media.SmokeChecks.csproj
```

This uses synthetic capture and a clocked fakesink, without opening the microphone or speakers.
It checks playout cadence and recovery after a 300 ms output stall, 10 ms capture, gain, gate,
both neural modes with the echo probe, shared capture ownership and native peer restart. It does
not measure acoustic echo reduction or replace an end-to-end network test.

Before release, compare against native playback with packet loss, jitter and a short outage:
check intelligibility, recovery without growing playout delay, per-user volume and muting,
then test echo cancellation on speakers and device changes during a call.
