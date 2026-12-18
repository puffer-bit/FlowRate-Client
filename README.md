> [!WARNING]
> FlowRate Client is still under development. Bugs, incomplete features, and breaking changes may occur.

> [!WARNING]
> **Video has not been tested on NVIDIA graphics cards.** Screen sharing, watching streams and cameras on NVIDIA hardware (NVENC and NVDEC) may not work or may be unstable.

> [!CAUTION]
> **End-to-end encryption is not implemented yet.** Messages, files and other chat content are not encrypted end-to-end. The server operator can read **any** message, including private chats and groups. Do not treat FlowRate as private from the server's administrator.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="src/Client/Client.Avalonia.Assets/AppIcons/Headphones/svg/wordmark-on-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="src/Client/Client.Avalonia.Assets/AppIcons/Headphones/svg/wordmark-on-light.svg">
    <img src="src/Client/Client.Avalonia.Assets/AppIcons/Headphones/svg/wordmark-on-light.svg" alt="FlowRate" width="720">
  </picture>
</p>

# FlowRate Client

Voice, screen sharing, and chat for communities running their own FlowRate server.

FlowRate Client is a desktop application for Windows, macOS, and Linux. Connect to your community’s server to exchange messages, join voice sessions, and share your screen.

You need a running FlowRate server to connect. Ask your community administrator for its address and any required password.

[Download builds](https://github.com/puffer-bit/FlowRate-Client/releases) · [Report an issue](https://github.com/puffer-bit/FlowRate-Client/issues) · [Third-party notices](THIRD-PARTY-NOTICES.md)

## Contents

- [What you can do](#what-you-can-do)
- [Server compatibility](#server-compatibility)
- [Platforms and packages](#platforms-and-packages)
- [Getting started](#getting-started)
- [Chat and formatting](#chat-and-formatting)
- [Settings and personalization](#settings-and-personalization)
- [Local data and protection](#local-data-and-protection)
- [Desktop launch options](#desktop-launch-options)
- [Troubleshooting](#troubleshooting)
- [License](#license)

## What you can do

### Voice and screen sharing

- Join voice sessions, mute your microphone, deafen playback, and adjust individual participants' volume.
- Make one-to-one audio calls from personal chats. Incoming calls appear in FlowRate notifications with Accept and Decline buttons. Offline Android recipients receive an encrypted push call notification when FCM or the push relay is configured and their device is registered. Only the recipient hears the repeating ringing signal, until the call is answered, declined, cancelled or times out. Calls use the existing microphone and playback controls, and store their outcome and duration in chat history.
- Configure microphone and output devices, voice gating, noise suppression, echo cancellation, and automatic gain control.
- Use desktop global hotkeys for common voice actions.
- Share a screen or window from desktop, with audio where supported by the capture backend.
- Watch screen shares on demand and adjust screen sharing and video settings.
- Use hardware video paths where the operating system, driver, codec, and capture backend support them.
- Make media, interface sounds and, on Windows and Linux, other applications quieter while someone speaks (Settings → Audio). Each group has its own switch and amount for your own speech and for others'; only media while others speak is on by default.
- See which bots receive voice or video: a bot that records or listens carries a mark next to its name.

Camera sharing is available in desktop hybrid sessions alongside screen sharing. Use the small
arrow beside the broadcast button to choose Camera or Screen; the main button uses the last
successfully started kind, remembered across restarts. Camera tiles open automatically and have
no sound or viewer controls. Settings → Video offers separate Screen and Camera codec preferences.
Camera sharing requires the updated client, coordinator, and capture runtime. Calls in direct chats
and groups allow the camera and screen sharing too. See [camera capture](src/Client/Client.GStreamer/Docs/CameraCapture.md) for runtime details.

Session settings can select AV1 for screen sharing when the server and all viewers support it;
H.264 remains the default. AV1 requires an updated coordinator and SFU. Desktop builds using
libwebrtc also need native libraries rebuilt from the updated sources on each platform; older
bundled binaries support H.264 and VP8 only. See [video codecs](src/Client/Client.GStreamer/Docs/VideoCodecs.md)
for runtime requirements and validation commands. Android viewing depends on the device's available decoders.

### Chat and community tools

- Exchange messages with Markdown formatting, mentions, images, and file attachments.
- Play supported audio and video attachments inside the client when media is enabled.
- Edit messages while preserving their original Markdown.
- Send without waiting: a message appears in the chat at once, dimmed with a clock while its files are compressed and uploaded, and is replaced by the stored message once the server has it. Messages sent while the connection is down wait in the chat and go once it is back, also after a restart of the client. A message the server refuses shows a red mark with the reason and can be retried, put back into the input, or cancelled.
- See a preview of the first link of a message: the site, title, description and picture, fetched by the server. The composer shows the preview while the link is typed; closing it sends the message without one.
- Track unread messages and mute individual chats.
- Create personal conversations and groups within a server. Switch between server channels and personal chats from the server name menu; the existing create-session action follows the selected list.
- See the latest message in the personal chat list. Group owners can rename groups, manage participants, and transfer ownership; other participants can leave.
- Manage sessions, roles, and moderation actions according to the permissions granted by the server.
- Keep saved server identities and local user notes.

### Everyday use

- Switch between English, Russian, Spanish, Japanese, and Chinese.
- Customize appearance, notification sounds, and application behavior.
- Protect the local database with optional encryption and, where available, store its password in the system keyring.
- Receive desktop updates through installed Velopack packages, with separate release and development channels. An update that changes the protocol or cannot open the current database is marked and asks in a dialog before it downloads; such a version can be skipped.
- Start with temporary diagnostic options without changing saved preferences.

## Server compatibility

FlowRate Client 1.0.0 speaks protocol 4 and needs FlowRate Server 1.0.0 or newer. A server with an older protocol refuses the connection, and so does a 1.0.0 server for clients before 1.0.0. Protocol 4 grows only by optional additions, so later 1.x clients and servers keep working together.

## Platforms and packages

The packaging scripts target the following platforms:

| Platform | Package forms | Notes |
|---|---|---|
| Windows x64 | `Setup.exe`, standalone `.zip` | Installed packages support automatic updates. |
| Linux x64 | `.AppImage`, standalone `.tar.gz` | Installed packages support automatic updates. |
| macOS arm64 (Apple silicon) | `Setup.pkg`, `FlowRate.app` in a standalone `.zip` | Installed packages support automatic updates. Signed ad hoc only: allow the first start in System Settings → Privacy & Security, or run `xattr -dr com.apple.quarantine FlowRate.app`. |

A server can also serve the client in the browser: when **Web client** is on in the coordinator settings, opening `https://<server>:<port>/app` starts FlowRate on that server. The browser client keeps its data in the browser's storage (one tab owns it at a time), reloads into a newer version when the server has one, and offers the full application for download from its top bar. See [desktop launch options](#desktop-launch-options) for what browser mode leaves out.

Choose an asset for your platform from [GitHub Releases](https://github.com/puffer-bit/FlowRate-Client/releases). Available assets depend on the release. Desktop JIT and NativeAOT variants use separate update channels.

Desktop release packages include the .NET runtime or a native executable, together with their media libraries. End users do not need to install .NET or GStreamer separately. Keep the accompanying libraries and runtime folders alongside the executable when unpacking a standalone archive.

The Linux GStreamer bundle is built against glibc 2.35. Its documented baseline includes Ubuntu 22.04+ and Debian 12+. It still depends on the host's graphics drivers and relevant system audio libraries; see the [runtime compatibility notes](src/Client/Client.GStreamer/Build/README.md#compatibility).

Standalone archives do not update themselves. Replace them manually with a newer archive. Application files and user data are stored separately, including when using an installed package.

On Linux, `flowrate-linux.sh` adds FlowRate to the application menu with its icon, so the window groups under it in the dock. For the AppImage, download `FlowRateClient-<platform>-install.sh` next to it and run it; for the standalone archive, run `flowrate-linux.sh` from the unpacked folder. It installs for the current user into `~/.local/opt/flowrate` without root. `--autostart` starts FlowRate minimized at login, and `~/.local/opt/flowrate/flowrate-linux.sh --uninstall` removes it again (`--purge` also removes the user data).

## Getting started

1. Download and install or extract the package for your platform.
2. Launch FlowRate and open the connection dialog.
3. Enter the server address supplied by your administrator. The client's default coordinator port is `26666`; use the server's configured port if it differs.
4. Select a saved identity or create a new one, and provide a server password if required.
5. Open a chat or join an available voice session. Session creation and administrative actions depend on your server permissions.
6. Check microphone and playback devices in Settings before speaking.

For a server running on the same machine with the default port, the address is `127.0.0.1:26666`.

### Links and QR codes

A `flowrate://` link or its QR code fills in a form; the client never connects or logs in until you confirm it there.

| Link | Where it comes from | What it opens |
|---|---|---|
| `flowrate://connect?host=…&port=…&cert=…` | **Share server link** in the server menu: a QR code and a link on desktop, the share sheet on Android. | The connection dialog on that server. |
| `flowrate://login?host=…&port=…&cert=…&code=…` | **Open in FlowRate** next to a one-time login code in the control panel. | The connection dialog on that server, logging in with the code. |
| `flowrate://link?code=…&host=…&port=…` | The QR code a new device shows while it waits to be added by another device of the account. | **Security → Add device** with the code, on the device that scans it. |

`cert` is the SHA-256 fingerprint of a certificate the system cannot verify. The client trusts it without asking only for the server of the link, and still warns when a server presents a different certificate than the one trusted before. Links carry no server password or account secret.

On Android, the connection dialog and **Security → Add device** have a scan button that reads these QR codes with the code scanner of Google Play services. A phone camera opens the links as well. Desktop builds register the `flowrate` scheme: the Windows installer and updates do it, the macOS app declares it, and `flowrate-linux.sh` adds it to the menu entry. A link opened while FlowRate runs goes to the running window, and a connect or login link opened at start replaces the automatic connection.

## Chat and formatting

The message editor supports these Markdown forms:

| Formatting | Syntax | Desktop shortcut |
|---|---|---|
| Bold | `**text**` | `Ctrl+B` |
| Italic | `*text*` | `Ctrl+I` |
| Strikethrough | `~~text~~` | `Ctrl+Shift+X` |
| Inline code | `` `code` `` | `Ctrl+E` |
| Fenced code block | Three backticks around a block | `Ctrl+Shift+E` |
| Link | `[label](https://example.com)` | `Ctrl+K` |

The input flyout exposes the same formatting commands with icons. Commands wrap the selection or insert delimiters at the caret when nothing is selected. The link command selects the destination so you can replace it immediately.

Other Markdown block syntax remains plain text. Messages retain their source Markdown for editing, while selection and copying use the displayed text. Code backgrounds, text, and icons follow the active theme, including theme changes while chat is open.

With `--no-media`, audio and video attachments appear as files to download or open externally instead of playing inside the client.

## Settings and personalization

Settings cover appearance, audio, video, screen sharing, hotkeys, behavior, storage, saved accounts, experimental features, and debug logs.

Use appearance settings to adjust the theme and chat presentation. The experimental settings switch the message view between a list with avatars and names and bubbles with your own messages on the right and the time inside each bubble; bubbles are drawn only while experimental features are on. Audio settings separate voice devices and processing from interface sounds. Storage settings manage locally cached media; saved identities and database protection are managed separately from disposable media cache.

Behavior → Playback includes **Keep the screen on while watching streams**, enabled by default. It applies immediately to shared-screen and camera viewing on Windows, macOS, Linux, and Android. Closing the last watched stream or disconnecting restores normal display sleep. Android also restores normal display sleep while the app is in the background. Linux requires a desktop portal with idle inhibition support. **Keep the screen on while sharing your screen** next to it, also on by default, does the same for as long as you share your own screen, through reconnects as well; on macOS a display that goes to sleep ends the capture. Locking the screen by hand is not prevented.

Options supplied on the command line apply to the current process. Affected settings are disabled in the interface for that launch. The settings header indicates safe mode, disabled media, and software rendering where applicable.

## Local data and protection

### Data directory

The desktop data directory contains `client.db`, logs, media cache, sound packs, and other persistent local state.

| Operating system | Default location |
|---|---|
| Windows | `%LocalAppData%\FlowRate` |
| Linux | The .NET `LocalApplicationData` directory plus `FlowRate`, normally `~/.local/share/FlowRate` |
| macOS | `~/Library/Application Support/FlowRate` |

Choose another directory with `--data-dir`:

```powershell
.\FlowRate.exe --data-dir "D:\FlowRateData"
```

Relative paths resolve against the working directory. Missing directories are created, and startup checks that the directory is writable. An invalid or unwritable path stops startup with exit code `1`.

Selecting a different directory does not move existing data. Supply the option on each launch that should use it. Close the client before copying its database or moving the data directory.

### Database encryption

Database encryption is configurable in Settings; it is not a claim that every local file is encrypted. The database implementation uses SQLite3 Multiple Ciphers with ChaCha20-Poly1305. Password storage in the system keyring depends on platform availability. Without a stored password, an encrypted database needs to be unlocked at startup.

Database encryption protects local database contents. It does not encrypt downloaded attachments, logs, or sound packs, and does not imply end-to-end encryption of conversations. Keep access to your database password when backing up encrypted data; copying the database alone does not transfer a password stored in another machine's keyring.

### Multiple instances

By default, a second desktop launch activates the running application. To allow separate processes, start the **first** process with `--allow-multiple-instances`.

For independent test clients, give each process a separate `--data-dir`. Allowing another process to start does not make sharing a database safe or bypass database locks.

## Desktop launch options

| Option | Behavior |
|---|---|
| `--data-dir PATH` | Use a custom data directory. |
| `--minimized` | Start in the tray after initialization; unlock and recovery prompts remain visible. |
| `--allow-multiple-instances` | Allow subsequent launches to open separate instances; set this on the first process. |
| `--no-media` | Disable voice and video media while keeping OpenAL interface sounds available. |
| `--safe-mode` | Disable media, global hotkeys, automatic connections, and session restoration. |
| `--no-auto-connect` | Skip automatic connections and session restoration; manual connections remain available. |
| `--disable-updates` | Disable update checks and controls for this launch. |
| `--no-file-logging` | Disable file logging; keep the in-memory journal. |
| `--log-level LEVEL` | Set `verbose`, `debug`, `information`, `warning`, `error`, or `fatal`; `info` and `warn` are aliases. |
| `--software-rendering` | Render the application interface in software. |
| `--lang CODE` | Override the interface language with `en`, `ru`, `es`, `ja`, or `zh`. |
| `--help`, `-h` | Print help and exit before opening application data. |
| `--version` | Print the application version and exit before opening application data. |
| `flowrate://…` | Open a [FlowRate link](#links-and-qr-codes); the system passes it when a link is opened. |

Value options also accept `--name=value`. Options can be combined. Run the examples below from the extracted application directory:

```powershell
.\FlowRate.exe --safe-mode --lang en --log-level debug
```

```bash
./FlowRate --no-auto-connect --software-rendering
```

Unknown arguments, repeated options, and invalid or missing values stop startup with exit code `1`. Overrides do not overwrite saved preferences. An application-triggered restart after an update preserves launch options and the absolute data path.

`--no-media` avoids loading GStreamer and libwebrtc. Microphone and video settings are unavailable, voice sessions cannot be joined or restored, and chat media uses downloadable files. Restart without the option to restore media.

The WebAssembly host sets its own internal `--browser` argument. Desktop launches reject this argument; browser mode cannot be enabled in a desktop build. The settings header identifies browser mode with a blue indicator in the same style as the launch-mode notices. Browser mode currently disables voice and video media and global hotkeys. It hides tray and custom title bar settings and omits the application updater, update checks, and update controls. Browser updates come from reloading the hosted application.

Safe mode does not automatically enable software rendering; combine `--safe-mode --software-rendering` when investigating both startup and graphics problems.

## Troubleshooting

| Symptom | What to check |
|---|---|
| A second launch opens the existing window | This is normal single-instance behavior. Start the first process with `--allow-multiple-instances` for separate test processes. |
| Startup fails before the main window | Check data-directory permissions and command-line values. Try `--safe-mode`; add `--software-rendering` if graphics initialization is involved. |
| Voice or video is unavailable | Remove `--no-media` or `--safe-mode`, check device permissions, and inspect media runtime errors in the journal. |
| Screen sharing fails on Linux | Check PipeWire, the appropriate xdg-desktop-portal backend, capture permissions, graphics drivers, and required GStreamer elements. |
| Software rendering changes UI behavior but capture still fails | `--software-rendering` controls the application interface; media capture and encoding have separate platform requirements. |
| An extracted archive does not update | Standalone archives require manual replacement; use an installed package for automatic updates. |
| An encrypted database cannot be opened | Verify its password and keyring availability, and check that another process is not holding the database. |

For a useful issue report, include the client build, OS, package type, reproduction steps, launch options, selected media transport, and relevant journal output. Review logs for private server addresses, identities, or message content before sharing them.

For source builds, tests, and contribution instructions, see the [development guide](DEVELOPMENT.md).

## License

FlowRate Client is licensed under the [GNU Affero General Public License v3.0](LICENSE) (`AGPL-3.0-only`), starting with version 0.8.1, with an [additional permission](LICENSE-EXCEPTION.md) to publish it through application stores. Releases up to 0.7.1 were published under the MIT License and stay under it.

The libraries published as the `FlowRate.*` NuGet packages stay under the MIT License, so bots and integrations built on them may use any license. Each of their folders carries its own `LICENSE`:

| Under the MIT License | Folder |
|---|---|
| `FlowRate.Client.Platform`, `.Core`, `.Application`, `.WebSockets`, `.Api`, `.Hosting`, `.WebRTC`, `.LibWebRTC`, `.GStreamer`, `.Hybrid`, `FlowRate.Client` | `src/Client/Client.<name>` |
| `FlowRate.Shared.Core`, the protocol | `src/Shared` (a separate repository) |

Everything else, the application and its interface on every platform, its storage and its settings, is under the AGPL-3.0.

Bundled libraries retain their own licenses and distribution requirements; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and the notices shipped alongside release packages.

Contributions need a signed [contributor license agreement](CLA.md): the first pull request asks for it.
