## BlueStar v1.7.0

### What's New & Improved
* **BLU Membership & UI Customization:** Added BLU membership (shared device slot with ReFix and online key revocation verification), 8 layouts with per-section variants, 26 illustrated styles, editable accent/theme colors, loading skeletons when switching uncached instances, refined Big Picture instance layout, vertical Library default (+20% card sizing), draggable Recent Instances carousel, Play/Update button parity, and platform icons beside Home instance names.
* **Manifest Providers, SmokeAPI & Steam Fallback:**
  * Added **Hubcap** manifest provider ([#1](https://github.com/Coronitaa/BlueStar/issues/1)) under Community API settings as an automatic archive fallback when DepotBox has no manifest.
  * Updated **SmokeAPI** DLLs and preselected SmokeAPI by default in the setup installer.
  * Added a last-resort download retry using the active local Steam session (when Steam is running and signed in) for titles with restricted anonymous access such as CS:GO (`AppID 4465480`).
* **Engine Detection, Mod Loaders & Playtime:**
  * Improved game root detection for nested depot subfolders and engine classification across Unity, Unreal Engine, and Source / Source 2 (eliminating false Source 2 detections from Steamworks redistributables).
  * Added **UE4SS** management for Unreal titles (`ue4ss/Mods` discovery, version picker, install/uninstall, settings) and architecture-aware **BepInEx** installs (Mono/IL2CPP, x86/x64, `patchers` scan), with loader folder buttons only enabled when valid directories exist and loader/modpack controls gated cleanly behind BLU.
  * Fixed mod uninstall backup restoration when target subdirectories are missing, showed Steam Workshop item titles, and surfaced clear read-only diagnostics for WindowsApps / Xbox installs.
  * Upgraded process playtime tracking across profile switches, multiple simultaneous game processes, and Microsoft Store helper launchers, plus a multi-instance launch button for ReFix LAN / Mixed emulators.
  * Restored Epic Games Store and Microsoft Store imports in the navigation `+` menu.
* **Performance, Localization, Accessibility & Linux Support:**
  * Virtualized the Library grid, offloaded image disk I/O and decoding off the UI thread, eliminated idle timers, lowered animated backdrop frame rates, and persistently cached Explore tag game counts across launches.
  * Expanded Spanish localization, improved keyboard navigation/focus visuals and badge contrast, hardened Linux/WSL cross-platform mod and path handling, and relicensed the project to **GPL-3.0-or-later**.

---
**Full Changelog**: https://github.com/Coronitaa/BlueStar/compare/v1.6.6...v1.7.0
