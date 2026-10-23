# ScreenBridge 0.8.1

**English** | [繁體中文](RELEASE_NOTES.zh-TW.md)

Release baseline: **2026-10-23**. Windows and Android version: **0.8.1**;
Android version code: **53**.

## Soundboard

- Mix sound effects into the original physical microphone through the EFX APO
  and `ScreenBridgeAudio` service. Keep that microphone selected in voice apps.
- Remove VB-CABLE and the virtual-audio-input implementation. Local playback
  follows the Windows default output; Deck settings contain microphone selection.
- Set each sound action's volume from 0–200%, and the computer-wide soundboard
  master from 0–100%. The master affects effects on both output paths, including
  active sounds, without changing voice gain.
- Offer play/toggle/stop choices and **Stop all sounds** in the Sounds library.

Implementation: [audio engine](../windows/src/ScreenBridge.Audio/SoundboardEngine.cs)
and [microphone APO](../windows/native/ScreenBridge.MicApo/MicApo.cpp).

## Deck and media panels

- Expose short-press, double-press, and long-press groups in the action editor.
  Drag actions between groups to change their trigger.
- Size the desktop deck from its grid and Key Size together. Editor zoom and
  Android sizing stay independent; large grids use the editor's zoom and pan.
- Preserve desktop placement by monitor, grid size, and Key Size.
- Update the media-panel editor with the Deck's theme, shared layout validation,
  layer controls, and hardware-monitor presentation.
- Restore monitoring across subsequent Deck openings and improve smart-home
  state handling for intermittent Xiaomi availability.

Implementation: [action groups](../windows/src/ScreenBridge.App/VirtualDeckEditor.ActionGroups.cs),
[desktop sizing](../windows/src/ScreenBridge.App/VirtualDeckOverlayWindow.xaml.cs),
and [media layout rules](../windows/src/ScreenBridge.Protocol/MediaLayoutRules.cs).

## Spotify startup

Replace the 30-second cache of an empty startup player response with a bounded
startup refresh window. Track lists show **Loading tracks…** while playback
context is being read; volume stays unknown until a value is confirmed.
Concurrent consumers still share reads and respect rate-limit cooldowns.

Implementation: [player cache](../windows/src/ScreenBridge.Host/Input/SpotifyClient.cs)
and [startup regression checks](../windows/tests/ScreenBridge.SpotifyCheck/ObserverChecks.cs).
The 488-check Spotify regression run used an isolated fake API; it was not a
real-account cold-start timing measurement.

## Plugins

Hide the **Plugins** button. Retain existing plugin data and runtime code.
Unprotected packages with JSON manifests are the retained compatibility scope;
DRM-protected Marketplace packages, including ChatGPT & Codex 1.0.1.9, are
unsupported. See [plugin documentation](VIRTUAL_DECK_PLUGINS.md).

## Packaging and documentation

The installer is `ScreenBridge-0.8.1-win-x64-setup.exe`. Packaging verifies its
payload and saves the SHA-256 receipt and file manifest. Regression and live
checks run separately; packaging does not report them as passed. Build
intermediates are cleaned automatically.

Both READMEs embed playable [display, media-panel, and Virtual Deck demos](../vid/README.md).
The media-panel recording was replaced and the Virtual Deck recording added
on 2026-10-23. Optimized demos are versioned; the full-size Deck recording is
preserved locally. Static demo covers have been removed. Keep the videos
during cleanup. See [building](BUILDING.md) and [architecture](ARCHITECTURE.md).
