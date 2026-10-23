# ScreenBridge 0.8.1

**English** | [繁體中文](RELEASE_NOTES.zh-TW.md)

2026-10-23 · Changes since **0.7.2** · Windows and Android **0.8.1**

Update the bundled Android receiver to 0.8.1 to use the new Deck and monitoring
widgets.

## Virtual Deck

- Add a control deck for Android and the Windows desktop. Connect Android over
  USB or encrypted Wi-Fi; open the desktop Deck with `Ctrl+Shift+Space`.
- Arrange custom grids, resize and drag keys, create nested pages, pin controls
  across pages, and import or export `.sbdeck` layouts with their images.
- Use PNG, JPEG, SVG, animated GIF, and animated WebP key images, optional labels,
  and separate active appearances.
- Assign different actions to short presses, double presses, and long presses,
  with conditions and delays. Actions include shortcuts, text, apps, media,
  volume, Windows controls, MIDI, webhooks, and OBS.
- Switch profiles automatically with the foreground Windows app.
- Size desktop Decks from the grid and Key Size, and remember their placement.
  Editor zoom and Android sizing remain independent.

## Soundboard

- Add a sound library and Deck sound actions. Mix effects with your voice through
  the selected physical microphone, keeping that microphone selected in voice apps.
- Set each sound action from 0–200% and the computer-wide soundboard master from
  0–100%, without changing microphone voice volume.
- Play, toggle, or stop individual sounds, or stop all sounds. Local playback
  follows the Windows default output.

## Spotify

- Add playback controls and a scrollable track list following the Windows
  player's playlist or queue, with covers, artists, and the current track marked.
- Play selectable playlist tracks on Windows, load more rows while scrolling,
  and customise list size, font, covers, and artist visibility on desktop and Android.
- Refresh tracks and volume during initial playback loading and show loading status.

## Smart home

- Add controls for supported smart-home devices, including light power, RGB
  colour, brightness, and colour temperature. Use sliders or dials for supported controls.
- Show device state on keys, switch supported lights between white and colour
  modes, and improve updates when Xiaomi devices become intermittently available.

## Monitoring and media panels

- Add hardware monitoring to Deck keys and media panels, with sensor selection
  for CPU, GPU, memory, storage, network, and other available readings.
- Show values, gauges, bars, trends, and colour thresholds; Deck keys can display
  current, minimum, maximum, or average readings.
- Run full sensor scans through an isolated elevated monitoring agent, keeping
  the main app unelevated. Restore monitoring when reopening a Deck.
- Update the media-panel editor with the Deck theme, layer controls, zoom and
  pan, and layout validation.

## Other updates

- Retry capture startup while Windows settles after display creation or mode changes.
- Update the bilingual READMEs and add playable display, media-panel, and Deck demos.
