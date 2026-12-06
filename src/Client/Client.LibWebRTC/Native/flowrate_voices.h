// The voices a peer plays, one per section, with their playback volumes, their levels and, for a host that
// asks for it, their sound.

#ifndef FLOWRATE_VOICES_H
#define FLOWRATE_VOICES_H

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <map>
#include <memory>
#include <mutex>
#include <string>

#include "rtc_audio_track.h"

#include "flowrate_webrtc.h"

namespace flowrate {

// Where the sound of the voices goes, shared by the sinks of all of them
class VoiceReceiver {
 public:
  // Null stops it; waits for a voice being handed out, so none comes once it returns
  void Set(fr_voice_audio_callback on_audio, void* context);

  void Deliver(const std::string& mid, const int16_t* samples, int frames, int sample_rate, int channels);

 private:
  // Recursive: the callback may stop the receiver from inside
  std::recursive_mutex mutex_;
  std::atomic<bool> is_set_{false};
  fr_voice_audio_callback on_audio_ = nullptr;
  void* context_ = nullptr;
};

// How loud a voice we receive is, from its sound before the playback volume scales it: the level of
// the statistics is taken after, so a voice turned down or muted would never read as speaking. Hands the
// sound on to the receiver as well
class LevelSink : public libwebrtc::AudioTrackSink {
 public:
  LevelSink(std::string mid, std::shared_ptr<VoiceReceiver> receiver)
      : mid_(std::move(mid)), receiver_(std::move(receiver)) {}

  void OnData(const void* audio_data, int bits_per_sample, int sample_rate, size_t number_of_channels,
              size_t number_of_frames) override;

  // The peak since the previous call, of 16-bit samples
  int Take() { return peak_.exchange(0); }

 private:
  const std::string mid_;
  const std::shared_ptr<VoiceReceiver> receiver_;
  std::atomic<int> peak_{0};
};

class Voices {
 public:
  ~Voices() { Clear(); }

  // The voice of a section came, or another one replaced it
  void Attach(const std::string& mid, libwebrtc::scoped_refptr<libwebrtc::RTCAudioTrack> track);

  // 0 silences it; kept for a voice that has not come yet
  void SetVolume(const std::string& mid, double volume);

  // See fr_peer_set_voice_receiver
  void SetReceiver(fr_voice_audio_callback on_audio, void* context) { receiver_->Set(on_audio, context); }

  // Adds one {"type":"flowrate-voice-level","mid":...,"peak":...} per voice to a JSON array being
  // written, after json = "[" and what is in it already, and starts the next window of each level
  void AppendLevels(std::string& json);

  void Clear();

 private:
  struct Voice {
    libwebrtc::scoped_refptr<libwebrtc::RTCAudioTrack> track;
    std::unique_ptr<LevelSink> level;

    void Release();
  };

  std::mutex mutex_;
  std::map<std::string, Voice> voices_;
  std::map<std::string, double> volumes_;
  const std::shared_ptr<VoiceReceiver> receiver_ = std::make_shared<VoiceReceiver>();
};

}  // namespace flowrate

#endif
