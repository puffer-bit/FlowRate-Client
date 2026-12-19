// The video of the page: which codecs the browser receives and decodes itself, as its receivers say. Asked once at
// start, before the settings and the sessions read it.

import { canReceiveVideo } from './video-receive.js';

let support = '[]';

/** Reads the codecs of the receivers; a page that cannot show what it receives decodes nothing. */
export async function init() {
    const found = new Set();
    const codecs = canReceiveVideo() ? RTCRtpReceiver.getCapabilities?.('video')?.codecs ?? [] : [];

    for (const codec of codecs) {
        switch (codec.mimeType.toLowerCase()) {
            case 'video/h264':
                found.add('H264');
                // H.264 High apart, for the block "the decoder does not take the profile" of the desktop
                if (/profile-level-id=64/i.test(codec.sdpFmtpLine ?? ''))
                    found.add('H264High');
                break;
            case 'video/vp8':
                found.add('VP8');
                break;
            case 'video/vp9':
                found.add('VP9');
                break;
            case 'video/av1':
                found.add('AV1');
                break;
        }
    }
    support = JSON.stringify([...found]);
}

/** The codecs found by init: ["H264", "H264High", "VP8", "VP9", "AV1"] or fewer. */
export function codecs() {
    return support;
}
