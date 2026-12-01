# ScreenBridge 0.9.0

**English** | [繁體中文](RELEASE_NOTES.zh-TW.md)

2026-11-25 · Changes since **0.8.1** · Windows and Android **0.9.0**

Update the bundled Android receiver to 0.9.0. Devices already running 0.8.1
over Wi-Fi can take the update over the same connection; see *App updates*.

## December 1 update

- A laptop's battery level now updates as it changes. Read through the hardware
  sensors, the level could stop at an old value after sleep or after plugging in
  or unplugging the charger. The new standard Battery level reading comes from
  Windows itself, matches the taskbar battery icon and needs no administrator
  rights; keys bound to the old sensor's charge level move to it on their own.

## November 29 update

- The desktop deck no longer shows a blurred border. Where Windows or a tweak
  tool such as Windhawk gives windows a backdrop, a blurred band appeared around
  the panel; the deck window now refuses any system backdrop and no longer has a
  transparent margin around it.
- Pages can be reordered in the editor's page menu: drag a row by the handle on
  its left onto another page. The first page is home; page keys find their page
  by its identity, so they still open the same page after a reorder.

## November 26 update

0.9.0 is repackaged under the same version number. The Android receiver moves to
build 66, which paired phones receive on their own.

- The installer drops from 194 MB to 78 MB: the five Windows programs now share
  one bundled .NET runtime instead of carrying a copy each. Nothing needs to be
  installed separately.
- The Android package keeps only the ARM builds phones use, from 55 MB to 36 MB.
- Phone deck: the body fills the whole screen, camera cutout included; the keys
  grow out to the side edges while keeping clear of the camera; page buttons are
  round buttons set into the body below the keys and are no longer cut off by the
  screen edge.
- Knobs are larger, close to the size of a key cap, on the desktop and the phone.
- New System volume control: a knob or slider sets the whole computer's volume,
  or the key can raise, lower or toggle mute. The knob shows the actual volume.
  Mute and microphone keys on the desktop deck show their real state too.
- The default frame color is now #191919.
- The editor's action sheet, component library and sound entries are restyled:
  field names on the left and a Run choice for steps; library categories start
  collapsed, with only the selected key's category open.
- Adding a second action to a key keeps the key's icon and title.
- In the media panel editor, clicking empty space clears the selection.
- Spotify playlists on the phone show album covers, supplied by the computer when
  the phone cannot reach Spotify.
- Arc-style monitor keys are laid out again so the reading always fits.
- The sensor list scrolls through to the last entry instead of jumping a whole
  group at a time, and numbered sensors sort in order (Core #2 before Core #10).
- In the app volume list, System Sounds shows as a name instead of a resource
  path.

## A rebuilt Android receiver

The Android and iOS receiver is now one Flutter application, and the video path
it uses on Android is the platform's own rather than a port of it.

- Receive, reassemble, decrypt and decode video entirely in the platform on
  Android. A Dart isolate cannot raise its thread priority, hold the
  low-latency Wi-Fi lock, mark video traffic, or avoid allocating for every
  datagram, and every frame it assembled had to cross back over the platform
  channel before it could be decoded.
- Carry USB video on a channel of its own, answered off the interface thread.
- Composite the video surface through SurfaceControl where the device supports
  it (Android 14 and Vulkan), so no interface pass ever touches a video frame.
- Match the screen's refresh rate to the stream, declare the stream's frame
  rate to the compositor, and ask the system for uninterrupted scheduling while
  a stream is on screen.
- Report which decoder the device chose, and split decode latency into the
  receiver's own queueing and the decoder's own time.

## Virtual Deck: a Stream Deck look

Every key is now a physical key cap with an LCD set into it, the way a Stream
Deck key is, on the phone and on the desktop alike.

- Show state on the key's face instead of as a glow: a switch that is on lights
  its LCD in its own colour, one that is off greys its mark, and an empty slot
  is a dark LCD.
- Add a status LED to switches and colour keys, set into the cap below the
  glass: green while on, dark while off, and the light's own colour on colour
  and colour-temperature keys.
- Add an LCD look to the Deck settings: Enhanced, or Strongest, which adds a
  pixel grid.
- Draw monitor keys as a sparkline, a bar, text or an arc. Keys saved with the
  ring or dual-ring style draw as an arc.
- Draw knobs as a knob in a ring of 21 LEDs, sitting on the panel, always
  square (1×1 or 2×2).
- Let photos fill the key. Logos draw at the size of the built-in icons, level
  with the app icons beside them.
- Give key titles one fixed size. The editor stops a title at what fits, shows
  how much room is left, and marks over-long titles in older layouts.
- Run the desktop Deck's now-playing key edge to edge, and give the phone's
  page controls a pill each.
- Show the editor's action list with a coloured tile per category, and a dot
  for whether each smart-home device is online.

## Icons

- Give each function its own drawing. Volume up and down, app volume, sound
  effects, the four display modes, OBS studio mode and preview, and white or
  colour mode each shared another key's picture. Keys already saved move to
  the new drawing; an icon picked by hand stays.
- Add 31 icons: bulbs, lamps, a TV, air conditioning and other appliances, ten
  app logos (Discord, YouTube, Twitch, Steam, Google Drive, Chrome, Teams,
  WhatsApp, Telegram and GitHub), and everyday ones such as games, calendar and
  mail.
- Group the icon picker into nine categories, every drawing shown once. A
  search hides the groups it finds nothing in.
- Give a smart bulb's key a bulb rather than a house.

## Smart home

- Find a device again after its address changes (Kasa, Yeelight, WiZ, LIFX and
  Xiaomi) from the background reads, rather than only once a command has
  failed.
- Log any command that takes over a second, and any that waits over half a
  second behind another.

## Media panel

- Size value widgets to their reading.
- Lay the built-in templates out on a grid.

## App updates

- Restore self-update on Android. It was dropped in the move to Flutter because
  iOS cannot install applications; iOS now answers with that, and Android
  installs as it always did, with the signature and version checked first.
- Send a link to the build instead of the build itself, for receivers that ask
  for one. A Flutter release is several times the single-packet limit, so this
  is the only way it reaches a device over Wi-Fi. The device fetches it from
  the computer, checks its length and SHA-256, and installs from disk.
- Advertise the version of the installed package rather than a constant, so the
  computer never offers an update that cannot apply.

## Encoding

- Split each frame across the graphics card's encoders where there is more than
  one. Left on automatic the driver declines below 4K, so a 2560x1600 stream
  never used the second one.
- Report encode time once a second, for every encoder, beside the receiver's own
  counters. Nothing measured it before: the timestamp the receiver works from is
  stamped after encoding, so every latency number downstream excluded it.
- Add AMD's own encoder interface. Media Foundation drives the same silicon but
  exposes none of the low-latency controls this stream depends on. Machines
  without an AMD driver are unaffected; the runtime ships with the driver.

## Other changes

- Remove the desktop Deck's keyboard shortcut. A system-wide chord is pressed
  by accident far more often than on purpose; the button on the Deck card
  opens the same window.
- Find iOS receivers with Bonjour (DNS-SD), which works under Apple's
  local-network permission.
- Keep Spotify and smart-home sign-ins in Windows Credential Manager.
- Make the main window's add button a square as tall as the cards beside it.

## Fixes

- Stop the media panel editor crashing when a widget whose track colour was
  left at the default shows its colour fields.

- Send the video session identity as the hexadecimal the computer parses.
  Sending the number ended every Wi-Fi display session at the handshake.
- Keep the asset cache inside a budget, and flush a transferred file to disk
  before it is renamed into place.
- Refuse a layout from a newer computer instead of drawing it half-right, and
  refuse two panel widgets that share one identity.
- Reconnect by itself after the Wi-Fi drops, after sleep, and when the app
  starts, with the last session restored.
