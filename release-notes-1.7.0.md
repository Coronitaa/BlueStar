## BlueStar v1.7.0

### What's New & Improved
- **BLU membership** shared with ReFix: 8 layouts with per-section variants, 26 illustrated styles (each with its own animated scene, card art, font and texture) and editable colours. Free users keep the current look.
- **Hubcap manifests** ([#1](https://github.com/Coronitaa/BlueStar/issues/1)): add your Hubcap API key in Settings and BlueStar uses it when DepotBox has no manifest.
- **Mods:**
  - BepInEx now installs the right build for each Unity game (Mono or IL2CPP, 32 or 64-bit).
  - Games inside subfolders are detected.
  - Steam Workshop items you subscribed to show up with their titles.
  - Xbox and Microsoft Store installs (such as Palworld) get a clear message when the folder is read-only.
- **UE4SS** for Unreal games: version picker, install, uninstall and settings editor.
- **Faster:**
  - The library only builds the cards on screen.
  - Images load off the UI thread.
  - Animated backgrounds use much less CPU.
- **Animations:** short animations for pages, cards, dialogs and buttons. They turn off when Windows animations or the in-app setting are off.
- More of the interface is translated to Spanish.

---
**Full Changelog**: https://github.com/Coronitaa/BlueStar/compare/v1.6.6...v1.7.0
