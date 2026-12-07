import { dotnet } from './_framework/dotnet.js'
import * as storage from './storage.js'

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

const config = dotnetRuntime.getConfig();

await dotnetRuntime.runMain(config.mainAssemblyName, [globalThis.location.href]);
