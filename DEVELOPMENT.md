# Client development

For runtime components and implementation boundaries, see the [technical documentation](docs/technical/README.md).

## Building from source

Run the following commands from the repository root unless a section says otherwise.

### Prerequisites

- Git, including submodule support.
- The .NET 10 SDK.
- NuGet access for package restore.
- For desktop media: a bundled GStreamer runtime, or a compatible system installation for a Debug build.
- For native media rebuilds and NativeAOT: the platform-specific tools described below and in the linked build guides.

### Clone the repository

```bash
git clone --recurse-submodules https://github.com/puffer-bit/FlowRate-Client.git
cd FlowRate-Client
```

For an existing clone:

```bash
git submodule update --init --recursive
```

`src/Shared` is the [FlowRate Shared](https://github.com/puffer-bit/FlowRate-Shared) submodule containing shared protocol types. Keep it at the revision recorded by this repository when building the client.

### Build and run desktop

Build the desktop application project:

```bash
dotnet build src/Client/Client.Avalonia.Desktop/Client.Avalonia.Desktop.csproj -c Debug
dotnet run --project src/Client/Client.Avalonia.Desktop
```

For UI or chat work without a media runtime:

```bash
dotnet run --project src/Client/Client.Avalonia.Desktop -- --no-media --no-auto-connect
```

A Debug build can fall back to a system GStreamer installation when no bundled runtime is present. A Release desktop build requires the bundled runtime for its runtime identifier. Building managed code successfully does not by itself verify voice or screen capture on the target machine.

### Prepare desktop media libraries

GStreamer artifacts are generated locally and are not tracked in Git. Build or collect the bundle using the platform guide:

- [GStreamer runtime build and verification](src/Client/Client.GStreamer/Build/README.md): Linux Docker build, Windows collection, required plugins, licenses, and output layout.
- [libwebrtc runtime build](src/Client/Client.LibWebRTC/Build/README.md): native sources, pinned dependencies, platform tools, and exported API verification.
- [libwebrtc integration](src/Client/Client.LibWebRTC/README.md): transport, screen streams, and audio behavior.

GStreamer output lives under `src/Client/Client.GStreamer/Build/artifacts/<rid>/`. MSBuild copies the matching runtime alongside the desktop executable. libwebrtc binaries live under `src/Client/Client.LibWebRTC/Build/prebuilt/<rid>/`; consult its build guide before changing the native API or rebuilding those binaries.

## Tests and development tools

### Automated tests

The test projects cover application behavior, infrastructure, WebSocket handling, localization, and the shared protocol. CI runs test projects individually on Windows and Linux without building the application hosts.

Run one project while working on its area:

```bash
dotnet test src/Client/Client.Application.Tests/Client.Application.Tests.csproj -c Release
dotnet test src/Client/Client.Infrastructure.Tests/Client.Infrastructure.Tests.csproj -c Release
dotnet test src/Client/Client.WebSockets.Tests/Client.WebSockets.Tests.csproj -c Release
dotnet test src/Client/Client.Avalonia.Localization.Tests/Client.Avalonia.Localization.Tests.csproj -c Release
dotnet test src/Shared/Shared.Tests/Shared.Tests.csproj -c Release
```

To run every current test project in PowerShell without building the application projects:

```powershell
$testProjects = Get-ChildItem src/Client, src/Shared -Recurse -Filter *.Tests.csproj
foreach ($project in $testProjects) {
    dotnet test $project.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed: $($project.FullName)" }
}
```

The repository also has `src/Scripts/bash/test.sh` and `src/Scripts/powershell/test.ps1`. These invoke the whole solution, so they need its workloads and build prerequisites. See [the CI test workflow](.github/workflows/tests.yml) for the project-by-project approach.

### Media checks and test clients

| Tool | Purpose |
|---|---|
| [Client.TestBot](src/Client/Client.TestBot/README.md) | Join a real server with headless users; send test tones or files, exercise chat and screen sharing, and collect load statistics. |
| `Client.Media.SmokeChecks` | Run media integration checks that require the relevant native runtimes. |
| [Video preview lab](src/Client/Client.Avalonia.Video.Preview/README.md) | Inspect Linux PipeWire capture and the production video renderer without a network session. |
| `Client.IconGenerator` | Repository tooling for application icons. |

For example, start a tone-producing bot against a local test server:

```bash
dotnet run --project src/Client/Client.TestBot -- --server 127.0.0.1:26666
```

The bot needs a reachable server, an available session, and the appropriate media runtime. Its certificate behavior is intended for testing; read its guide before using it outside a local test setup.

## Publishing packages

The publish scripts prepare self-contained packages under `dist/<version>/<platform>/`. Use the script for the host platform.

### Linux

```bash
bash src/Scripts/bash/publish.sh
bash src/Scripts/bash/publish.sh --aot
```

The default target is `linux-x64`. Linux GStreamer runtime construction requires Docker. The script documents additional tools, including Python and tools needed for media preparation.

### Windows

```powershell
powershell -ExecutionPolicy Bypass -File src/Scripts/powershell/publish.ps1
powershell -ExecutionPolicy Bypass -File src/Scripts/powershell/publish.ps1 -Aot
```

The default target is `win-x64`. Follow the script prerequisites for Visual Studio C++ build tools and a Windows SDK when native build steps are needed.

### macOS

```bash
bash src/Scripts/bash/publish.sh --target osx-arm64
bash src/Scripts/bash/publish.sh --target osx-arm64 --aot
```

The `osx-arm64` build (Apple silicon) can only be made on macOS. Its GStreamer runtime is collected from the installed GStreamer framework (`src/Client/Client.GStreamer/Build/mac/collect.sh`). The package is signed ad hoc only.

Cross-platform desktop packaging requires the other platform's prepared native runtime. NativeAOT builds must run on their target operating system. Prefer the matching host for each platform.

Use `--dev` / `-Dev` for development builds and `--notes FILE` / `-Notes FILE` to supply release notes. Installed desktop packages use Velopack feeds with separate channels for Windows, Linux, JIT, NativeAOT, and development builds. See the script help before preparing a release.

### NuGet library packages

The client libraries are also published to nuget.org as `FlowRate.*` packages, for other hosts such as bots; `FlowRate.Client` references them all. The list and requirements are in [the package README](src/Client/Client.Package/README.md); which projects are packed and their metadata are in `src/Directory.Build.props`.

```bash
bash src/Scripts/bash/pack.sh                    # 0.0.0-local.<date> into artifacts/packages
bash src/Scripts/bash/pack.sh 0.1.0 /tmp/feed
bash src/Scripts/bash/pack.sh --gstreamer-runtime linux-x64   # FlowRate.Client.GStreamer.Runtime.linux-x64
```

The output folder works as a local feed (`dotnet nuget add source <folder> --name flowrate-local`) for a bot developed against unpublished changes. Pushing a tag `sdk-v<version>` runs the tests, packs every package with that version, and publishes them through `.github/workflows/packages.yml` with nuget.org Trusted Publishing: no stored API key, only a policy on nuget.org and the `NUGET_USER` secret (the nuget.org profile name), see the comment at the top of the workflow. The package version is separate from the client version.

The GStreamer runtime of the client goes out as `FlowRate.Client.GStreamer.Runtime.<rid>` (linux-x64, win-x64, osx-arm64), packed from `src/Client/Client.GStreamer/Build/artifacts/<rid>`: locally from a runtime built there, in CI from `.github/actions/gstreamer-runtime`, which `build.yml` takes too. Its version is that of GStreamer (`GSTREAMER_RUNTIME_VERSION` in `packages.yml`), published on the same `sdk-v*` tag and skipped while nuget.org has it; see `src/Client/Client.GStreamer/Build/package/README.md`.

## Architecture and repository layout

The code separates domain concepts and application use cases from persistence, network transports, media backends, and platform UI composition. Shared view models and reusable Avalonia resources are separated from platform services in the application host.

| Path under `src/` | Responsibility |
|---|---|
| `Client/Client.Core` | Domain models, media settings, and media primitives (SDK). |
| `Client/Client.Core.App` | Interface settings and themes, emoji, composer editing, push payloads. |
| `Client/Client.Analyzers` | What the measurements of the client mean: issues, delay and coder of a video stream and its sound. Plain classes, no interface. |
| `Client/Client.Application` | Coordinator/session logic and the service ports a host implements (SDK). |
| `Client/Client.Application.App` | The application side of it: settings, sounds, links, updates, push, account backup, chat cache. |
| `Client/Client.Infrastructure` | SQLite repositories and migrations, local cache, and release-note retrieval. |
| `Client/Client.Api` | Server API integration. |
| `Client/Client.Hosting` | Entry point of a host built on the packages, such as a bot: registration, state in memory or files, login with a saved device, certificate policy, staying online. |
| `Client/Client.WebSockets` | WebSocket connection and messaging. |
| `Client/Client.WebRTC` | Shared WebRTC negotiation and protocol support. |
| `Client/Client.LibWebRTC` | libwebrtc transport, native bridge, and runtime build resources. |
| `Client/Client.GStreamer` | Desktop media capture, processing, codec pipelines, and runtime loading. |
| `Client/Client.OpenAL` | Desktop interface and notification audio. |
| `Client/Client.Avalonia.ViewModels` | Shared view models and presentation services. |
| `Client/Client.Avalonia.Desktop` | Desktop entry point, main window, platform services, and packaging profiles. |
| `Client/Client.Avalonia.Android` | Android entry point and platform services: notifications, calls, media, and what the mobile views ask of the phone. |
| `Client/Client.Avalonia.Views.Common` | Views shared by every platform and the dialog contract (`IDialogPresenter`) the hosts implement. No windows and no platform APIs. |
| `Client/Client.Avalonia.Views.Desktop` | The interface for a pointer and a large screen. Host services come through interfaces such as `IDesktopHost`. |
| `Client/Client.Avalonia.Views.Mobile` | The interface for a finger and a phone screen. What it needs of the phone comes through `IMobilePlatform`. |
| `Client/Client.Avalonia.Controls` | Reusable Avalonia controls, including shared menu components. |
| `Client/Client.Avalonia.Styles` | Shared styles and theme resources. |
| `Client/Client.Avalonia.Assets` | Shared icons, fonts, and application artwork. |
| `Client/Client.Avalonia.Localization` | Interface translations and localization support. |
| `Client/Client.Avalonia.Video` | Video frame presentation through GPU or memory-backed paths. |
| `Client/Client.Platform` | Operating-system helpers shared by the libraries and their hosts: native environment variables, the platform name, native log categories. No dependencies. |
| `Client/Client.Package` | The `FlowRate.Client` NuGet meta-package: no code, depends on every library package. |
| `Client/Client.Tools` | Host-side utilities of the client: launch options, paths, logging setup, and build information. The libraries do not reference it. |
| `Client/*.Tests`, `Shared/Shared.Tests` | Automated test projects. |
| `Shared` | Git submodule with server/client protocol definitions. |
| `Scripts/bash`, `Scripts/powershell` | Build, run, test, publish, and development helper scripts. |

Repository-level files include [third-party notices](THIRD-PARTY-NOTICES.md), release-note sources supplied when publishing, and [GitHub Actions workflows](.github/workflows).

## Contributing

Pull requests need a signed [contributor license agreement](CLA.md): the CLA check asks for it once, and one signature covers every later contribution. The application is under the AGPL-3.0 and the `FlowRate.*` libraries under the MIT License (see the License section of the [README](README.md)); code added to a library project is under the MIT License.

Start with [AGENTS.md](AGENTS.md) for repository conventions. Write documentation and code comments in English. Keep changes aligned with the existing separation between application logic, platform services, and shared UI resources.

For menu changes, use the shared `Flyout` and `MenuItemButton` components and existing styles. Use icons from the shared icon collection, with theme-aware brushes. Consult the existing [chat message flyout](src/Client/Client.Avalonia.Views.Desktop/Views/Sessions/Chat/ChatMessageFlyout.axaml) before adding a menu.

Run the test projects relevant to your change. UI, capture, audio-device, and native media changes also need manual checks on the affected platform; managed unit tests cannot establish driver or device compatibility.

