#include "flowrate_runtime.h"

#include <cstdlib>
#include <mutex>
#include <vector>

#include "libwebrtc.h"
#include "src/rtc_peerconnection_factory_impl.h"
#include "src/rtc_rtp_sender_impl.h"

#include "flowrate_logging.h"

namespace flowrate {
namespace {

// Never destroyed: the threads of libwebrtc run until the process is gone, and would find them
// destroyed by the exit handlers
std::mutex& g_mutex = *new std::mutex();
libwebrtc::scoped_refptr<libwebrtc::RTCPeerConnectionFactory>& g_factory =
    *new libwebrtc::scoped_refptr<libwebrtc::RTCPeerConnectionFactory>();

}  // namespace

bool Runtime::Initialize() {
  std::lock_guard<std::mutex> lock(g_mutex);

  if (g_factory != nullptr)
    return true;

  ConfigureLogging();

  // Read once, by everything created afterwards. FLOWRATE_WEBRTC_FIELD_TRIALS ("Name/Value/...")
  // replaces them all, to try something out. Measured with the stamped test picture of TestBot:
  // - abort_further: the first probe of a screen shared right after joining was capped at twice
  //   the bitrate of the voice, and its result, about 150 kbit/s, replaced the start bitrate; the
  //   screen then went below the network for 15 s, with 2 s of pictures queued in the pacer
  // - ForcePlayoutDelay 0: a picture goes to the decoder as soon as it is whole, as in the GStreamer
  //   transport. The timing of libwebrtc otherwise added 10-20 ms on a clean network, and on one
  //   that reorders packets it ran away to 1-2 s
  // - HeaderExtensionNegotiateMemory off: the first round is offered on behalf of the SFU, with
  //   audio sections that carry no header extensions, and libwebrtc then kept every audio section
  //   we offered without them, transport-cc included. Without feedback on the voice there is no
  //   estimate before a screen starts and no probe when it does: the screen took 45-60 s to reach
  //   its bitrate, with up to 1.3 s in the pacer. With it, the screen is at its bitrate in 4-5 s
  // - VideoRateControl alr_probing, alr_interval 2 s: a screen that sends less than the estimate
  //   allows, as one that stands still, is probed, and the estimate climbs in steps of two. Without
  //   it a drop of the estimate came back only as fast as the screen sent: 1.9 to 24 Mbit/s took 50 s
  std::vector<libwebrtc::string> trials;
  const char* custom = std::getenv("FLOWRATE_WEBRTC_FIELD_TRIALS");
  trials.emplace_back(custom != nullptr ? custom
                                        : "WebRTC-Bwe-ProbingConfiguration/abort_further:true,"
                                          "skip_if_est_larger_than_fraction_of_max:1.0,alr_interval:2s/"
                                          "WebRTC-ForcePlayoutDelay/min_ms:0,max_ms:0/"
                                          "WebRTC-HeaderExtensionNegotiateMemory/Disabled/"
                                          "WebRTC-VideoRateControl/alr_probing:true/");

  libwebrtc::LibWebRTC::InitializeWithFieldTrials(libwebrtc::vector<libwebrtc::string>(trials));

  if (!libwebrtc::LibWebRTC::Initialize())
    return false;

  auto factory = libwebrtc::LibWebRTC::CreateRTCPeerConnectionFactory();

  if (factory == nullptr || !factory->Initialize())
    return false;

  g_factory = factory;
  return true;
}

libwebrtc::scoped_refptr<libwebrtc::RTCPeerConnectionFactory> Runtime::Factory() {
  std::lock_guard<std::mutex> lock(g_mutex);
  return g_factory;
}

webrtc::scoped_refptr<webrtc::PeerConnectionFactoryInterface> Runtime::NativeFactory() {
  auto factory = Factory();

  if (factory == nullptr)
    return nullptr;

  return static_cast<libwebrtc::RTCPeerConnectionFactoryImpl*>(factory.get())->peer_connection_factory();
}

webrtc::RtpSenderInterface* NativeSender(libwebrtc::RTCRtpSender* sender) {
  return static_cast<libwebrtc::RTCRtpSenderImpl*>(sender)->rtc_rtp_sender().get();
}

}  // namespace flowrate
