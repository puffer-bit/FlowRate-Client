import { dotnet } from './_framework/dotnet.js'
import * as storage from './storage.js'
import * as site from './site.js'

const is_browser = typeof window != "undefined";
if (!is_browser) throw new Error(`Expected to be running in a browser`);

// Avalonia cancels the default of every key it is given, the developer tools of the browser too: their keys stop
// on the window before it, so the browser still opens them (F12, Ctrl+Shift+I/J/C, Cmd+Option+I/J/C on a Mac)
addEventListener('keydown', event => {
    const tools = event.key === 'F12' ||
        ((event.ctrlKey && event.shiftKey || event.metaKey && event.altKey) && ['KeyI', 'KeyJ', 'KeyC'].includes(event.code));
    if (tools)
        event.stopImmediatePropagation();
}, { capture: true });

// One tab owns the data: another one waits on its screen until the user takes the data over
if (!await storage.acquire())
    await storage.showBlocked();

const dotnetRuntime = await dotnet
    .withDiagnosticTracing(false)
    .withApplicationArgumentsFromQuery()
    .create();

// The data folder is read from IndexedDB before the application opens its database
await storage.mount(dotnetRuntime.Module);

// A link after the # opens what it asks; the server of the site fills the connect form of a client with none saved
const args = [];
const link = site.takeLink();
if (link)
    args.push('--link', link);
const server = await site.serverLink();
if (server)
    args.push('--server-link', server);

// The client the site serves changes with its server: an open page offers to reload
site.watchVersion(() => storage.flush());

const config = dotnetRuntime.getConfig();

// Main returns once the application has started: the loading screen gives way to it
try {
    await dotnetRuntime.runMain(config.mainAssemblyName, args);
} finally {
    hideLoading();
}

function hideLoading() {
    const loading = document.getElementById('loading');
    if (!loading)
        return;
    loading.classList.add('closing');
    setTimeout(() => loading.remove(), 200);
}
