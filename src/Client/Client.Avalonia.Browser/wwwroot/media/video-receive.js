// The screens and cameras a peer connection receives, on the side of the page. The browser decodes them itself, as
// it plays any received track: each track a section carries plays in a <video> of its own, which .NET only places
// over its tile (BrowserVideoSurface). Its counters come from getStats. What .NET hears of it goes through the
// callback of the peer, see Event in peer.js.

// How often the counters are read and sent on
const StatsInterval = 1000;

/** Whether the page can show what it receives: video.js offers no codec otherwise. */
export function canReceiveVideo() {
    return typeof RTCRtpReceiver !== 'undefined' && typeof HTMLVideoElement !== 'undefined';
}

export class VideoReceiver {
    /**
     * @param connection The RTCPeerConnection whose receivers are read.
     * @param events What the peer tells .NET: size(inbound, width, height), decoding(mid, inbound, json),
     *   stats(json), as peer.js wires them.
     */
    constructor(connection, events) {
        this.connection = connection;
        this.events = events;

        // What each section carries now, by mid: { inbound, pause, element, receiver, previous, decoder, shown }
        this.receives = new Map();
        this.timer = null;
    }

    /**
     * What section <mid> carries now, or null for nothing. A new track gets a <video> of its own, which is
     * returned so that .NET can place it; null when the section keeps its track or shows nothing.
     */
    receive(mid, receive) {
        const current = this.receives.get(mid);

        if (receive === null) {
            if (current !== undefined)
                this.close(mid, current);
            return null;
        }

        if (current !== undefined && current.inbound === receive.inbound) {
            this.setPause(current, receive.pause);
            return null;
        }

        if (current !== undefined)
            this.close(mid, current);

        const receiver = this.connection.getTransceivers().find(transceiver => transceiver.mid === mid)?.receiver;
        if (receiver === undefined || receiver.track.kind !== 'video') {
            // Told before the round that brings the section ended: the next telling finds it
            console.debug(`[video] mid ${mid}: no video receiver yet`);
            return null;
        }

        const element = document.createElement('video');
        element.className = 'video-surface';
        element.muted = true;
        element.autoplay = true;
        element.playsInline = true;
        element.disablePictureInPicture = true;
        element.srcObject = new MediaStream([receiver.track]);
        document.body.appendChild(element);

        const entry = { inbound: receive.inbound, pause: -1, element, receiver, previous: null, decoder: null, shown: 0, toScreenMs: 0, toScreenCount: 0 };
        this.receives.set(mid, entry);

        element.addEventListener('resize', () => {
            if (element.videoWidth > 0 && element.videoHeight > 0)
                this.events.size(entry.inbound, element.videoWidth, element.videoHeight);
        });
        this.countShown(entry);
        this.setPause(entry, receive.pause);

        this.timer ??= setInterval(() => this.readStats(), StatsInterval);
        return element;
    }

    // A screen nobody sees is not played: the browser decodes it all the same, as long as the section carries it
    setPause(entry, pause) {
        if (entry.pause === pause)
            return;
        entry.pause = pause;
        if (pause === 0)
            entry.element.play().catch(() => { });
        else
            entry.element.pause();
    }

    // The frames the page really showed, where the browser tells: its own count, since a callback comes at most
    // once a frame of the page and only while the main thread is free, which .NET often keeps busy
    countShown(entry) {
        if (typeof entry.element.requestVideoFrameCallback !== 'function')
            return;
        const next = () => entry.element.requestVideoFrameCallback((_, metadata) => {
            entry.shown = metadata.presentedFrames ?? entry.shown + 1;
            // From the last packet of the frame to it being on the screen, on the clock of the page
            if (metadata.receiveTime > 0 && metadata.expectedDisplayTime > metadata.receiveTime) {
                entry.toScreenMs += metadata.expectedDisplayTime - metadata.receiveTime;
                entry.toScreenCount++;
            }
            if (this.receives.get(this.midOf(entry.inbound)) === entry)
                next();
        });
        next();
    }

    midOf(inbound) {
        for (const [mid, receive] of this.receives)
            if (receive.inbound === inbound)
                return mid;
        return null;
    }

    async readStats() {
        const streams = [];

        for (const [mid, entry] of [...this.receives]) {
            let report;
            try {
                report = await entry.receiver.getStats();
            } catch {
                continue;
            }
            report.forEach(stat => {
                if (stat.type === 'inbound-rtp' && stat.kind === 'video' && this.receives.get(mid) === entry)
                    streams.push(this.readStream(mid, entry, stat));
            });
        }

        if (streams.length > 0)
            this.events.stats(JSON.stringify(streams));
    }

    // One window of the counters of a stream, as the desktop measures its decoder and its presentation
    readStream(mid, entry, stat) {
        const now = {
            at: stat.timestamp,
            received: stat.framesReceived ?? 0,
            decoded: stat.framesDecoded ?? 0,
            dropped: stat.framesDropped ?? 0,
            decodeTime: stat.totalDecodeTime ?? 0,
            processing: stat.totalProcessingDelay ?? 0,
            assembly: stat.totalAssemblyTime ?? 0,
            shown: entry.shown,
        };
        // The first reading has no window before it: its rates are 0
        const before = entry.previous ?? now;
        entry.previous = now;

        const seconds = Math.max(0.001, (now.at - before.at) / 1000);
        const decoded = now.decoded - before.decoded;
        const decodeMs = decoded > 0 ? (now.decodeTime - before.decodeTime) * 1000 / decoded : 0;

        // The wait for the screen, as the desktop tells it after the decoder: from the last packet to the screen,
        // less what getStats already counts from the last packet to the decoded frame (its processing from the
        // first packet less the assembly from the first to the last; frames of one packet assemble in no time)
        let waitMs = 0;
        if (entry.toScreenCount > 0 && decoded > 0) {
            const toDecodedMs = ((now.processing - before.processing) - (now.assembly - before.assembly)) * 1000 / decoded;
            waitMs = Math.max(0, entry.toScreenMs / entry.toScreenCount - toDecodedMs);
        }
        entry.toScreenMs = 0;
        entry.toScreenCount = 0;

        // The decoder the browser took: told before the first statistics of it, and again when it takes another
        const name = stat.decoderImplementation ?? '';
        const hardware = stat.powerEfficientDecoder === true;
        if (now.decoded > 0 && name !== '' && (entry.decoder?.name !== name || entry.decoder?.hardware !== hardware)) {
            entry.decoder = { name, hardware };
            this.events.decoding(mid, entry.inbound, JSON.stringify({ inbound: entry.inbound, mode: name, hardware, stopped: false }));
        }

        return {
            mid,
            inbound: entry.inbound,
            decoder: entry.decoder === null ? null : {
                mode: entry.decoder.name,
                hardware: entry.decoder.hardware,
                inputPerSecond: (now.received - before.received) / seconds,
                outputPerSecond: decoded / seconds,
                decodeMs: { p50: decodeMs, p95: decodeMs, max: decodeMs, count: decoded },
                queued: 0,
                maxQueued: 0,
                minQueued: 0,
                dropped: now.dropped - before.dropped,
            },
            frames: {
                received: now.decoded,
                shown: now.shown,
                dropped: now.dropped,
                receivedPerSecond: decoded / seconds,
                shownPerSecond: (now.shown - before.shown) / seconds,
                waitMs,
                recentlyDropped: now.dropped - before.dropped,
            },
        };
    }

    close(mid, entry) {
        this.receives.delete(mid);
        entry.element.srcObject = null;
        entry.element.remove();
        if (this.receives.size === 0) {
            clearInterval(this.timer);
            this.timer = null;
        }
    }

    dispose() {
        for (const [mid, entry] of [...this.receives])
            this.close(mid, entry);
    }
}

/** Puts the picture where its tile shows it, in pixels of the page, or hides it. */
export function placeSurface(element, isShown, x, y, width, height) {
    if (!isShown) {
        element.style.display = 'none';
        return;
    }
    element.style.left = `${x}px`;
    element.style.top = `${y}px`;
    element.style.width = `${width}px`;
    element.style.height = `${height}px`;
    element.style.display = 'block';
}
