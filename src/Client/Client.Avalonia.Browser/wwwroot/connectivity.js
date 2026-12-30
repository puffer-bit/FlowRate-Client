// Whether the browser has a network, see Platform/BrowserConnectivityMonitor.cs.

export function isOnline() {
    return navigator.onLine;
}

export function watch(callback) {
    window.addEventListener('online', () => callback(true));
    window.addEventListener('offline', () => callback(false));
}
