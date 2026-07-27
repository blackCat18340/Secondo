# ScreenBridge Wire Protocol v1

Each packet starts with a 32-byte little-endian header:

| Offset | Size | Field |
|---:|---:|---|
| 0 | 4 | magic, ASCII `SBG1` |
| 4 | 2 | protocol version (`1`) |
| 6 | 2 | packet type |
| 8 | 4 | flags |
| 12 | 4 | payload length |
| 16 | 8 | monotonically increasing sequence |
| 24 | 8 | sender timestamp in microseconds |

The maximum payload is 16 MiB.

## Packet types

| Value | Name | Direction | Payload |
|---:|---|---|---|
| 1 | Hello | Windows to Android | UTF-8 JSON |
| 2 | Capabilities | Android to Windows | UTF-8 JSON |
| 3 | VideoConfig | Windows to Android | UTF-8 JSON |
| 4 | VideoFrame | Windows to Android | one H.264 Annex-B access unit |
| 5 | PairingRequired | Android to Windows | UTF-8 JSON |
| 6 | PairingConfirm | Windows to Android | UTF-8 JSON |
| 7 | PairingResult | Android to Windows | UTF-8 JSON |
| 8 | TouchFrame | Android to Windows | compact touch-contact frame |

## Pairing

Every `Hello` includes a stable Windows `hostId`, a `purpose` (`pair` or
`stream`), and an optional random `pairingToken`. Android must not accept
`VideoConfig` or `VideoFrame` until that token has been authorized.

For a remembered token, a `pair` connection receives a successful
`PairingResult`; a `stream` connection receives `Capabilities` and can
continue normally.

For a new or forgotten host, Android responds with `PairingRequired`
containing a request ID and a six-digit code. Both screens show the same code.
Windows sends `PairingConfirm` only after its user confirms the code and
chooses whether Windows should remember the Android device. Android separately
asks its user whether to allow and remember the Windows computer. A successful
`PairingResult` returns a 256-bit random token. The token is persisted
independently on either side only when that side's user selected its remember
option. A non-persisted token is consumed by the first authorized stream, so
the next connection must pair again.

The only video flag is bit 0 (`1`), which marks an IDR/key frame.

`VideoConfig` contains `mime`, `width`, `height`, `fps`, `bitrate`, and
`annexB`. SPS/PPS are repeated in-band before each IDR.

`TouchFrame` starts with an action byte (`0` down, `1` move, `2` up,
`3` cancel), the changed contact ID (`255` for move or cancel), and a
little-endian 16-bit contact count. Each contact is eight bytes: ID, reserved,
normalized X, normalized Y, and pressure. Coordinates use the full unsigned
16-bit range and pressure uses `0..1024`. At most ten contacts are sent.

Sequence numbers restart at zero for every connection. The first encoded frame
of each connection is an IDR.
