# BlueStar Launcher

[![License: GPL v3 or later](https://img.shields.io/badge/License-GPL--3.0--or--later-blue.svg)](LICENSE)
[![Platform: Windows](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-brightgreen.svg)]()
[![.NET 10.0](https://img.shields.io/badge/.NET-10.0%20WPF-purple.svg)]()
[![Release: v1.9.1](https://img.shields.io/badge/Release-v1.9.1-orange.svg)](https://github.com/Coronitaa/BlueStar/releases/latest)

BlueStar is a launcher for Steam games. It finds a game in its catalog, downloads it from Steam depots, installs what the game needs to run, sets up multiplayer with [ReFix](https://github.com/Coronitaa/ReFix), imports DLCs you own and manages mods, all from one app.

> **Status:** v1.9.1 (.NET 10/WPF, Windows x64) is the current stable release and the recommended download. A ground-up rewrite in [Blood](https://github.com/anomalyco/blood) 0.0.29 with a Rust depot engine is in development on the `feat/blood-migration` branch. It is **not released yet**: there are no Blood downloads, Windows and Linux arm64 builds have not been verified on real hardware, and feature parity with v1.9.1 is not claimed. See [docs/BLOOD_MIGRATION.md](docs/BLOOD_MIGRATION.md) for the honest parity map.

## Download

Get the latest stable version from [Releases](https://github.com/Coronitaa/BlueStar/releases/latest).

| Package | File | Notes |
| :--- | :--- | :--- |
| Setup (recommended) | `BlueStar-v1.9.1-Setup-win-x64.exe` | Installs for your user without asking for administrator rights. Installs the Visual C++ runtimes if they are missing, and WebView2 only if the PC doesn't have it. |
| Portable | `BlueStar-v1.9.1-Portable-win-x64.zip` | Extract and run `BlueStar.exe`. Includes WebView2 and the Visual C++ runtime DLLs. |
| MSIX | `BlueStar-v1.9.1-win-x64.msix` | Windows app package. |

Every stable package includes .NET 10, so there is nothing else to install.

Screenshots of the stable v1.9.1 app (WPF):

<img width="1432" height="875" alt="BlueStar v1.9.1 screenshot" src="https://github.com/user-attachments/assets/839d778f-39fd-4d7e-aa96-2e43800623d6" />
<img width="1429" height="872" alt="BlueStar v1.9.1 screenshot" src="https://github.com/user-attachments/assets/c6465f14-2a4c-4c63-8809-3c4c304fa144" />
<img width="1437" height="874" alt="BlueStar v1.9.1 screenshot" src="https://github.com/user-attachments/assets/ed4adc8e-f764-40f3-ba01-dbf04e5a76d9" />
<img width="1434" height="870" alt="BlueStar v1.9.1 screenshot" src="https://github.com/user-attachments/assets/c1fc7ba5-a8e9-4b85-ba7c-259e0443c971" />
<img width="1422" height="877" alt="BlueStar v1.9.1 screenshot" src="https://github.com/user-attachments/assets/650239fc-2c88-40d4-9323-f7df2f9dfb0c" />

## What it does

**Catalog.** BlueStar downloads a compressed catalog snapshot (`catalog.sqlite.zst`) and keeps it locally as a SQLite database (`catalog.db`), so search and filters work instantly and offline. Each game shows its DRM, launcher and Steam reviews. Explore can sort by downloads in the BlueStar community; sorting by release date leaves out games that are not out yet, and Coming soon only lists those.

**Downloads.** BlueStar downloads games from Steam depots, using manifests from DepotBox and ManifestHub. The installer only offers the depots and DLCs that match your Windows and its architecture. You can also pick the Steam download server in Settings (26 regions, a custom Cell ID, or automatic), or import a depot ZIP by dragging it in.

**Library.** Games installed by BlueStar, games in your Steam libraries and games in any folder you add show up in one library. BlueStar finds the executable and the engine (Unity Mono/IL2CPP, Unreal, Godot or native) by itself.

**Multiplayer with ReFix.** One click installs ReFix into a game, in one of three modes:
- **ReFix LAN + Online** (recommended) plays on your local network with no Steam client, and lets the game reach the Internet when it needs to. It has its own in-game overlay (Shift+Tab or the controller's Xbox / PS button) to see players on the network, join them and invite them, and player profiles with their own name, picture, SteamID and saves. With Steam installed, the overlay's Steam button adds your Steam friends to the same rooms.
- **ReFix LAN Offline** is the previous ReFix LAN: local network only, no Steam services.
- **ReFix Online Legacy** is the previous ReFix Online: plays over the Internet through the Steam client.

BlueStar never asks for administrator rights while deploying ReFix. Each game page shows how other players rated ReFix in that game, and BlueStar asks for your own rating when you close the game.

**Import DLCs.** Imports DLCs you own with SmokeAPI and CreamInstaller. Import only DLCs you own; BlueStar's developers are not responsible for misuse of this tool.

**Mods.** Mods require an active BLU membership. The Mods tab installs mods from the Steam Workshop, Thunderstore, Nexus Mods and CurseForge, or from a `.zip`, `.7z` or `.dll` you drop onto it.
- Every installed file is tracked with its SHA-256. Game files a mod replaces are backed up, and a failed install rolls the game folder back.
- Games with their own mods folder (RimWorld, Don't Starve Together, Project Zomboid) get the mod there. Unity games get BepInEx installed when a mod needs it.
- Modpacks export to a `.zip` with every mod file, and the BepInEx config for Unity games.

**Prerequisites.** Checks for Visual C++ 2015-2022 (x64 and x86), WebView2, DirectX, the .NET Desktop Runtime and Unreal Engine prerequisites, and installs the ones a game needs from official sources.

**Languages.** English and Spanish. BlueStar starts in Spanish if Windows is in Spanish, and in English otherwise. You can change it in Settings.

## Blood rewrite (preview, in development)

BlueStar is being rewritten in [Blood](https://github.com/anomalyco/blood) (pre-alpha, pinned to 0.0.29) next to the .NET code, with the depot engine reimplemented in Rust ([DepotDownloaderMod](https://github.com/Coronitaa/DepotDownloaderMod), GPL-3.0-or-later) as a sidecar process. The goal is one binary for Windows and Linux with the same GUI and a CLI with full management parity, keeping the same data formats (`instance.json`, `settings.json`, `blu.lic`). Anything not ported yet fails loudly (`not_ported`) instead of pretending to work. Product rules carry over: mods are a BLU membership feature, Import DLCs keeps its disclaimer, and secrets are never accepted as command-line arguments.

This is development work, not a release. There are no Blood packages to download yet, and the version in `blood/package.blood` has not been bumped for a Blood release. Before trying a build against real data, back up `%APPDATA%\BlueStar` and `%APPDATA%\ReFix` (or the Linux equivalents); a data downgrade back to v1.9.1 is not guaranteed until it has been tested.

| Platform | Stable v1.9.1 | Blood rewrite |
|---|---|---|
| Windows 10/11 x64 | Setup / Portable / MSIX | In development; not yet verified on real Windows; will require WebView2 Evergreen; unsigned for now, so SmartScreen will warn |
| Linux x64 | — | Developed and tested on Linux x64; no release package yet; needs system libraries (Wayland/X11, Vulkan) |
| Linux arm64 | — | Experimental; codegen-verified only, no CI or hardware run yet |
| Windows arm64 | — | Not supported (Blood limitation) |

Known gaps that matter most:

- **Mods on Linux:** BLU is currently `None` on Linux (the same as the .NET app), so mods are unusable there until that product decision changes.
- Windows x64, Linux arm64, WebView2/WebKitGTK, gamepads, BLU and real provider keys still need verification on real hardware; the CI workflows are designed in `docs/ci/` but not activated yet.
- The web panel opens in a separate window instead of being embedded, there is no operating-system file drag-and-drop, and clicking a protocol link while the app is already open does not raise its window yet.
- Steam QR login exists in the CLI (`steam login --qr`) and in the GUI (Settings → Advanced → Steam account, QR painted on canvas with cancel/logout); the login begin step was verified live, but a real scan still needs physical testing. Login captcha cannot be answered by design of the protocol and exits with a message suggesting QR.
- The active download queue lives in memory (history persists), and RAR/7z fixes or mods need an extractor already installed on the system; nothing is bundled for those formats.
- Code signing and MSIX/Store packaging for the Blood build are not defined yet.

The parity map in [docs/BLOOD_MIGRATION.md](docs/BLOOD_MIGRATION.md) is the source of truth for what is ported, verified or still missing. Build details live in [blood/README.md](blood/README.md), [docs/GUI_BUILD_LINUX.md](docs/GUI_BUILD_LINUX.md) and [docs/WEBVIEW2_BRIDGE.md](docs/WEBVIEW2_BRIDGE.md).

## Command line (for agents and scripts)

Full reference: [docs/CLI.md](docs/CLI.md). That reference describes the Blood CLI; the stable v1.9.1 binary has a smaller command set.

The same executable runs a CLI with the `cli` verb. Every command accepts `--json`, mutations accept `--dry-run`, destructive commands require `--yes`, and no command needs the GUI. The Blood CLI currently has 87 grouped commands (up from 55 in the .NET app), including installation post-steps, ReFix profiles, mod loaders, modpacks and Steam account login. Secrets are read from stdin or the environment, never from arguments, and mods commands enforce the same BLU gate as the GUI.

```bash
BlueStar cli doctor --json
BlueStar cli instances list --json
BlueStar cli instances launch "Hades" --wait --json
BlueStar cli catalog search "hades" --limit 5 --json
BlueStar cli            # interactive REPL
```

On Windows, until the Blood binary's console behavior is verified on real hardware, pipe its output in PowerShell (for example `BlueStar.exe cli doctor --json | Out-String`) so the shell waits for it and captures the exit code.

## Requirements

Stable v1.9.1:

- Windows 10 (64-bit, build 19041 or later) or Windows 11
- The Steam client, only to play with ReFix Online Legacy or to add Steam friends in ReFix LAN + Online

Blood rewrite, once packaged:

- Windows x64 with the WebView2 Evergreen runtime, or Linux x64/arm64 with Wayland/X11 system libraries and a Vulkan driver
- The Rust depot engine (`DepotDownloaderMod`) next to the main executable; release packages are expected to bundle it
- The Steam client only for the same ReFix cases as the stable app; depot downloads can be anonymous or use your Steam account through the engine

## Building from source

### Stable app (.NET)

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). [Inno Setup 6](https://jrsoftware.org/isinfo.php) is only needed to build the Setup.

```bash
git clone https://github.com/Coronitaa/BlueStar.git
cd BlueStar
dotnet test
dotnet run --project src/BlueStar.App
```

API keys for DepotBox and the mod providers are not in the repository. For local runs, copy `modkeys.example.json` to `modkeys.json` and fill in your own keys. Both `modkeys.json` and `depotbox.key` are ignored by git.

To build the stable release packages (Setup, Portable and MSIX):

```powershell
.\build-release.ps1 -Version 1.9.1
```

Run it without `-Version` and it asks for the version. Release builds store the keys encrypted inside `bluestar.dat`.

### Blood rewrite (preview)

You need the pinned Blood **0.0.29** toolchain (pre-alpha; other versions will break), Clang, Rust, and the depot engine static library in `blood/native/` — a clean tree does not link without it. Build the engine from [DepotDownloaderMod](https://github.com/Coronitaa/DepotDownloaderMod) (`rust/`, `cargo build --release --locked`) and place `libdepotdownloader_mod.a` (Windows: `depotdownloader_mod.lib`) in `blood/native/`, or use the packaging scripts under `packaging/blood/`, which build the engine first. Then:

```bash
cd blood
blood check
blood test
blood lint
blood build bluestar.main -o ./bluestar
./bluestar cli doctor --json
```

The GUI additionally needs wgpu-native present at build time; on Linux, `blood/tools/build-gui-linux.sh` fetches the pinned release, verifies its SHA-256 and installs it under `/usr/local` (see [docs/GUI_BUILD_LINUX.md](docs/GUI_BUILD_LINUX.md)). Without wgpu-native the binary builds but does not render. Without WebView2/WebKitGTK headers the web panel falls back to an honest stub (see [docs/WEBVIEW2_BRIDGE.md](docs/WEBVIEW2_BRIDGE.md)).

## Project layout

```
src/
  BlueStar.App/               WPF app (stable)
    tools/ReFix_deploy/       bundled ReFix release
  BlueStar.Core/              models and interfaces
  BlueStar.Infrastructure/    catalog, downloads, Steam, engine detection, mods, emulators, updater
  BlueStar.DepotDownloader/   DepotDownloader fork used by the stable app
  BlueStar.CatalogBuilder/    builds the catalog snapshot
  BlueStar.Package/           MSIX packaging
blood/                        Blood rewrite (preview): app, GUI, CLI, catalog generator
packaging/blood/              Blood portable packaging scripts (Linux/Windows)
docs/                         CLI reference, migration parity map, packaging and CI notes
tests/
  BlueStar.App.Tests/
  BlueStar.Core.Tests/
  BlueStar.Infrastructure.Tests/
build-release.ps1             builds every stable package
installer.iss                 Inno Setup script for the stable app
```

## Credits

Projects by the same author:
- [ReFix](https://github.com/Coronitaa/ReFix): the multiplayer fix BlueStar deploys.
- [DepotDownloaderMod](https://github.com/Coronitaa/DepotDownloaderMod): the depot engine. The stable app uses its .NET build; the Blood rewrite uses the Rust reimplementation as a sidecar.
- [BlueStar-Catalog](https://github.com/Coronitaa/BlueStar-Catalog): publishes the catalog snapshots.

Other projects and services:
- [Blood](https://github.com/anomalyco/blood): the language and `ui` toolkit the rewrite is built with.
- [wgpu-native](https://github.com/gfx-rs/wgpu-native) and WebView2Loader: GUI rendering and the web panel bridge in the Blood build.
- [aurelia](https://codeberg.org/Drackrath/aurelia-steam-vent) (GPL-3): Steam CM/CDN client used by the Rust depot engine.
- [SteamKit2](https://github.com/SteamRE/SteamKit) and [DepotDownloader](https://github.com/SteamRE/DepotDownloader) by SteamRE
- [SmokeAPI](https://github.com/acidicoala/SmokeAPI) by acidicoala
- [CreamInstaller](https://github.com/pointfeev/CreamInstaller) by pointfeev
- [Goldberg Emulator](https://gitlab.com/Mr_Goldberg/goldberg_emulator) by Mr_Goldberg and [gbe_fork](https://github.com/Detanup01/gbe_fork) by Detanup01
- [BepInEx](https://github.com/BepInEx/BepInEx)
- [ManifestHub2](https://github.com/SSMGAlt/ManifestHub2) by SSMGAlt
- [DepotBox](https://depotbox.lol)
- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [Polly](https://github.com/App-vNext/Polly), [Serilog](https://github.com/serilog/serilog), [QRCoder](https://github.com/codebude/QRCoder)

## License

[GPL-3.0-or-later](LICENSE). Copyright (C) 2026 Corøna and BlueStar contributors.
