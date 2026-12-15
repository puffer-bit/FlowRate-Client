/*
 * The voice of a session over libwebrtc (webrtc-sdk/libwebrtc), as a plain C interface for P/Invoke.
 * The counterpart of MediaPeer.java on Android: the description of the SFU is built on the .NET side,
 * this answers it and exchanges processed PCM with the desktop media engine.
 *
 * Callbacks come on the threads of libwebrtc: the signaling thread for the peer, the encoder and
 * decoder threads for the video. None of them may block for long.
 */
#ifndef FLOWRATE_WEBRTC_H
#define FLOWRATE_WEBRTC_H

#include <stdint.h>

#if defined(_WIN32)
#define FR_API __declspec(dllexport)
#else
#define FR_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct fr_peer fr_peer;
typedef struct fr_video_source fr_video_source;
typedef struct fr_audio_source fr_audio_source;

/* The values of RTCPeerConnectionState: new, connecting, connected, disconnected, failed, closed. */
typedef void (*fr_state_callback)(void* context, int state);

/* The local description of a round once it is done: our answer, or our offer once the answer is applied. */
typedef void (*fr_negotiated_callback)(void* context, const char* local_sdp);

/* Our offer of fr_peer_offer, applied as the local description; fr_peer_answer finishes the round. */
typedef void (*fr_offered_callback)(void* context, const char* local_sdp);

typedef void (*fr_failed_callback)(void* context, const char* error);

/*
 * Every report of a reading of the statistics, as a JSON array of RTCStats objects, and one object
 * {"type":"flowrate-voice-level","mid":...,"peak":0..32767} per voice we receive: its loudest sample
 * since the previous reading, before the playback volume.
 */
typedef void (*fr_stats_callback)(void* context, const char* json);

typedef struct fr_peer_callbacks {
    fr_state_callback state;
    fr_negotiated_callback negotiated;
    fr_failed_callback failed;
    fr_stats_callback stats;
    fr_offered_callback offered;
} fr_peer_callbacks;

/*
 * One message of the log of libwebrtc, without its line break. severity: 0 verbose, 1 info, 2 warning,
 * 3 error. Comes on whatever thread of libwebrtc wrote it, often while it holds a lock: it must return
 * quickly and must not call into this library.
 */
typedef void (*fr_log_callback)(int severity, const char* message);

/*
 * Passes the log of libwebrtc from min_severity up (as in fr_log_callback, 4 for none) to the callback,
 * in place of the previous one; NULL stops it. May be called before fr_initialize, to have its log too.
 */
FR_API void fr_set_log(fr_log_callback callback, int min_severity);

/* Loads libwebrtc and creates its factory once per process; 0 on failure. Opens no audio device. */
FR_API int fr_initialize(void);

/*
 * The audio device of the process has no hardware: the media engine owns it. The version of this
 * boundary, 1, is checked before fr_initialize. fr_pull_playout fills exactly 480 stereo frames
 * (960 samples) of the decoded and mixed voices, after NetEq, on the clock of the caller.
 */
FR_API int fr_audio_bridge_version(void);
FR_API void fr_pull_playout(int16_t* samples);

/*
 * A peer connection with a microphone track that stays muted until a section sends it. The
 * microphone is processed by the media engine and comes in through fr_peer_capture.
 */
FR_API fr_peer* fr_peer_create(const fr_peer_callbacks* callbacks, void* context);

/* A section we send in, and what goes into it. */
typedef struct fr_send_section {
    /* Null for a new section fr_peer_offer adds */
    const char* mid;
    /* What a new section is: 0 audio, 1 video */
    int kind;
    /* The picture of a video section; null sends nothing in one */
    fr_video_source* video;
    /* The sound of an audio section; null sends the microphone */
    fr_audio_source* audio;
} fr_send_section;

/*
 * Runs one round the SFU offers: applies its offer, puts what we send into the sections we send in (a
 * section not among them stops sending), and answers. The streams keep the SSRCs of our own offers.
 * Ends in callbacks.negotiated or callbacks.failed.
 */
FR_API void fr_peer_negotiate(fr_peer* peer, const char* offer, const fr_send_section* sends, int send_count);

/*
 * Starts a round we offer: puts what we send into the sections we send in, adds a section for each send
 * without a mid, in their order, makes the offer and applies it. Ends in callbacks.offered, after which
 * fr_peer_answer finishes the round, or in callbacks.failed, and the new sections are dropped.
 */
FR_API void fr_peer_offer(fr_peer* peer, const fr_send_section* sends, int send_count);

/* Applies the answer of the SFU to our offer. Ends in callbacks.negotiated or callbacks.failed. */
FR_API void fr_peer_answer(fr_peer* peer, const char* answer);

FR_API void fr_peer_set_microphone_enabled(fr_peer* peer, int is_enabled);

/* The next 10 ms of the processed microphone: 16-bit samples, interleaved when there are two channels. */
FR_API void fr_peer_capture(fr_peer* peer, const int16_t* samples, int frames, int sample_rate, int channels);

/* The playback volume of the voice of a section, 0 silences it. */
FR_API void fr_peer_set_volume(fr_peer* peer, const char* mid, double volume);

/*
 * The least time, in ms, the packets of a section we receive are held before they play; 0 leaves it to the
 * jitter buffer alone. A buffer that needs longer still takes it. Says nothing to a section that does not receive.
 */
FR_API void fr_peer_set_jitter_buffer(fr_peer* peer, const char* mid, int min_delay_ms);

/* Reads the statistics once; they come in callbacks.stats. */
FR_API void fr_peer_request_stats(fr_peer* peer);

/*
 * The sound of each voice we receive, on its own and before its playback volume: 10 ms of 16-bit samples
 * at a time, interleaved when there are two channels, with the mid of its section and the context of the
 * peer. Comes on the audio thread of libwebrtc, the one that mixes the voices for the playback: the callback
 * may not block, and the data is only valid during the call. Null stops it; no call comes once it returns.
 */
typedef void (*fr_voice_audio_callback)(void* context, const char* mid, const int16_t* samples, int frames,
                                        int sample_rate, int channels);
FR_API void fr_peer_set_voice_receiver(fr_peer* peer, fr_voice_audio_callback on_audio);

/* Closes the connection; no callback comes once it returns. */
FR_API void fr_peer_destroy(fr_peer* peer);

/*
 * One picture of a video stream we receive, as libwebrtc put it together from its packets: an H.264
 * access unit in Annex B with its parameter sets before a keyframe, or a whole VP8 frame. libwebrtc
 * only hands on what it can decode, so the stream starts with a keyframe and has no gaps. Comes on
 * the decoding thread of the stream, one per stream; the data is only valid during the call.
 * timestamp_ns is the RTP time of the picture in nanoseconds, counted from an arbitrary start.
 */
typedef void (*fr_video_frame_callback)(void* context, uint32_t ssrc, const uint8_t* data, int size,
                                        int64_t timestamp_ns, int is_keyframe);

/*
 * Where the pictures of every video stream of the process go, told apart by their SSRC. The video
 * is not decoded by libwebrtc: whoever receives them decodes them. Set before any video section.
 */
FR_API void fr_set_video_receiver(fr_video_frame_callback on_frame, void* context);

/* Asks the sender of a stream for a keyframe, for a decoder that cannot go on without one. */
FR_API void fr_video_request_keyframe(uint32_t ssrc);

/* The bitrate libwebrtc wants the pictures of a source encoded at now, in kbit/s. */
typedef void (*fr_bitrate_callback)(void* context, int kbps);

/* libwebrtc wants the next picture of a source to be a keyframe, as a viewer joined or lost one. */
typedef void (*fr_keyframe_request_callback)(void* context);

typedef struct fr_video_source_callbacks {
    fr_bitrate_callback bitrate;
    fr_keyframe_request_callback keyframe;
} fr_video_source_callbacks;

/*
 * A video we send whose pictures come encoded from outside: libwebrtc packetizes, paces and resends
 * them, and asks the source for its bitrate and its keyframes through the callbacks, which come on
 * its encoder thread. width and height are only what libwebrtc takes the stream for; max_framerate
 * is the most frames a second it lets through. Goes into a section through fr_peer_negotiate.
 */
FR_API fr_video_source* fr_video_source_create(const fr_video_source_callbacks* callbacks, void* context, int width,
                                               int height, int max_framerate);

/*
 * The next picture: an H.264 access unit in Annex B, with its parameter sets before a keyframe, or a
 * whole VP8 frame, in the codec of the section it is sent in. Copied; any thread, one at a time.
 */
FR_API void fr_video_source_push(fr_video_source* source, const uint8_t* data, int size, int is_keyframe);

/* Stops the source; no callback comes once it returns. A section that still sends it sends nothing. */
FR_API void fr_video_source_destroy(fr_video_source* source);

/* What became of the pictures of a source since the previous take, for the statistics of the media. */
typedef struct fr_video_send_stats {
    /* Pictures pushed, and the ones the encoder of a section took */
    int64_t pushed;
    int64_t encoded;
    /* From a push to the encoder taking the picture, in microseconds: the sum and the longest */
    int64_t queue_sum_us;
    int64_t queue_max_us;
} fr_video_send_stats;

/* Fills stats and starts the next window. */
FR_API void fr_video_source_take_stats(fr_video_source* source, fr_video_send_stats* stats);

/* What became of the pictures of a stream we receive since the previous take. */
typedef struct fr_video_receive_stats {
    /* Pictures handed to the receiver of fr_set_video_receiver */
    int64_t frames;
    /* From the first packet of a picture coming in to it being handed out, in microseconds: jitter buffer
       and assembly together */
    int64_t wait_sum_us;
    int64_t wait_max_us;
    /* How long the receiver took over a picture, in microseconds */
    int64_t handoff_sum_us;
    int64_t handoff_max_us;
} fr_video_receive_stats;

/* Fills stats of the stream with the SSRC and starts the next window; 0 when no such stream is received. */
FR_API int fr_video_take_receive_stats(uint32_t ssrc, fr_video_receive_stats* stats);

/*
 * A sound we send whose samples come from outside, as the sound of a shown screen: no processing of
 * the microphone touches it. Goes into a section through fr_peer_negotiate.
 */
FR_API fr_audio_source* fr_audio_source_create(void);

/*
 * The next 10 ms of the sound: 16-bit samples, interleaved when there are two channels. Any thread,
 * one at a time.
 */
FR_API void fr_audio_source_push(fr_audio_source* source, const int16_t* samples, int frames, int sample_rate,
                                 int channels);

/* Stops the source. A section that still sends it sends nothing. */
FR_API void fr_audio_source_destroy(fr_audio_source* source);

#ifdef __cplusplus
}
#endif

#endif
