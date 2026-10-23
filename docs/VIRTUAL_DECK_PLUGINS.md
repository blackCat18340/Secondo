# Virtual Deck plugins

**English** | [繁體中文](VIRTUAL_DECK_PLUGINS.zh-TW.md)

Applies to **ScreenBridge 0.8.1**. The **Plugins** button is hidden in this
release. The runtime and existing plugin data are retained; the contracts
below describe that implementation, not an available installation flow.
See [release notes](RELEASE_NOTES.md).

The retained installer accepts ScreenBridge `.sbplugin` packages and
unprotected `.streamDeckPlugin` packages. It checks manifests, paths,
executables, IDs, and expanded size before unpacking into the current user's
application-data directory.

## Marketplace compatibility

Support is limited to packages with a readable JSON `manifest.json`.
DRM-protected Marketplace manifests, including the inspected ChatGPT & Codex
1.0.1.9 package with an `ELGATO` binary header, cannot be imported. ScreenBridge
does not implement Elgato's DRM authorization or protected-file loading.
See [Elgato's distribution documentation](https://docs.elgato.com/streamdeck/sdk/introduction/distribution/#drm-protection).

## Stream Deck packages

ScreenBridge reads the standard `manifest.json`, lists each `Actions[].UUID`
in the button editor, and uses the action icon when one is supplied. A native
plugin receives the normal command-line registration values and connects to a
loopback WebSocket owned by ScreenBridge.

Device registration and key events report the selected deck's real grid size
and key coordinates. Virtual Deck layouts can use any custom grid from 1 x 1
through 100 x 100, bounded by the shared layout model.

The host implements the key-facing protocol used by executable plugins:

- `willAppear`, `willDisappear`, `keyDown`, and `keyUp`
- `didReceiveSettings` and `didReceiveGlobalSettings`
- `setSettings`, `setGlobalSettings`, `getSettings`, and `getGlobalSettings`
- `setTitle`, `setImage`, `setState`, `showOk`, and `showAlert`
- `openUrl` and `logMessage`

PNG, JPEG, WebP, SVG data, and image files inside the plugin directory can be
returned through `setImage`. Per-key and global settings are stored under
`%LOCALAPPDATA%\ScreenBridge\DeckPluginSettings` and survive app restarts.
JavaScript entry points run through `node.exe` when it is included with the
plugin or available to ScreenBridge. When an action declares a property
inspector, its settings page opens inside the Virtual Deck editor and uses the
standard property-inspector WebSocket messages. Encoder and dial actions are
not hosted by Virtual Deck.

## ScreenBridge packages

An `.sbplugin` is a ZIP archive containing a self-contained executable and a
manifest at its root:

```json
{
  "id": "com.example.controls",
  "name": "Example Controls",
  "version": "1.0.0",
  "executable": "Example.Controls.exe",
  "actions": [
    { "id": "toggle", "name": "Toggle" }
  ]
}
```

IDs may contain ASCII letters, digits, `.`, `-`, and `_`. The executable path
must remain inside the package.

For each press, ScreenBridge starts the plugin, writes one JSON request to
standard input, and waits up to ten seconds:

```json
{
  "type": "keyDown",
  "action": "toggle",
  "value": "",
  "settings": {
    "pluginId": "com.example.controls",
    "actionId": "toggle"
  }
}
```

Exit with code `0` when the action succeeds. To update the key, write one JSON
object to standard output:

```json
{
  "enabled": true,
  "active": true,
  "title": "On",
  "icon": "play",
  "iconData": "",
  "color": "#73F0C1"
}
```

`iconData` is a Base64-encoded key image of up to 1.5 MB. Empty fields leave
the configured appearance in place. `ScreenBridge.DeckPluginSdk` contains the
.NET request, state, and host types; other languages can use the same JSON
contract. The example's `1.0.0` is the plugin's own version, independent of
ScreenBridge 0.8.1.
