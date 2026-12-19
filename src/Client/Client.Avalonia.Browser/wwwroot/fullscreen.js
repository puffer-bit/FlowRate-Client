// The full screen of the page, which the button of a session asks for, see Platform/BrowserHost.cs. The browser may
// refuse it, and leaves it by itself on Escape: both are told back like any change.

let changed = null;

export function watch(callback) {
    changed = callback;
    document.addEventListener('fullscreenchange', () => changed?.(document.fullscreenElement != null));
}

export function isActive() {
    return document.fullscreenElement != null;
}

export function enter() {
    if (document.fullscreenElement != null)
        return;
    const request = document.documentElement.requestFullscreen?.({ navigationUI: 'hide' });
    if (request === undefined) {
        changed?.(false);
        return;
    }
    // Refused, as without a click just before: the session leaves the state it asked for
    request.catch(() => changed?.(document.fullscreenElement != null));
}

export function exit() {
    if (document.fullscreenElement != null)
        document.exitFullscreen().catch(() => {});
}
