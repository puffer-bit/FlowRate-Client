// The video of the page: what WebCodecs decodes here. Asked once at start, before the settings and the sessions
// read it; the worker that will decode the streams answers the same.

// The modes a user picks per codec, as Client.Browser.Platform.Media.BrowserVideo names them
const Modes = {
    'browser-gpu': 'prefer-hardware',
    'browser-cpu': 'prefer-software',
};

// What a stream can be: the codec strings carry a level high enough for 1440p at 120 fps.
// H.264 High is asked apart, for the block "the decoder does not take the profile" of the desktop
const Codecs = {
    H264: 'avc1.42e033',
    H264High: 'avc1.640033',
    VP8: 'vp8',
    VP9: 'vp09.00.51.08',
    AV1: 'av01.0.13M.08',
};

let support = '{}';

async function supports(codec, hardwareAcceleration) {
    try {
        const result = await VideoDecoder.isConfigSupported({
            codec,
            codedWidth: 2560,
            codedHeight: 1440,
            hardwareAcceleration,
            optimizeForLatency: true,
        });
        return result.supported === true;
    } catch {
        return false;
    }
}

/** Asks the browser about every codec and mode; a page without WebCodecs decodes nothing. */
export async function init() {
    const found = {};
    if (typeof VideoDecoder === 'undefined') {
        support = JSON.stringify(found);
        return;
    }
    const checks = [];
    for (const [name, codec] of Object.entries(Codecs)) {
        found[name] = [];
        for (const [mode, acceleration] of Object.entries(Modes))
            checks.push(supports(codec, acceleration).then(ok => ok ? { name, mode } : null));
    }
    for (const result of await Promise.all(checks))
        if (result !== null)
            found[result.name].push(result.mode);
    // The modes in the order of Modes: the GPU first, the automatic choice
    for (const name of Object.keys(found))
        found[name].sort((a, b) => Object.keys(Modes).indexOf(a) - Object.keys(Modes).indexOf(b));
    support = JSON.stringify(found);
}

/** The modes found by init, by codec: {"H264": ["browser-gpu", "browser-cpu"], ...}. */
export function decoders() {
    return support;
}
