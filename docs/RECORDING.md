# Recording Secondo on Devices

Notes for capturing footage of Secondo running, for the README cover and
similar. The cover scripts live in `vid/cover/` and the footage and renders
they make go to `artifacts/cover/`; neither is in git.

## Android devices

- Secondo lists no `emulator-*` serials. `adb connect 127.0.0.1:<console port
  + 1>` (5555, 5557) makes the same emulator appear as a normal device. Two
  emulators report the same model; tell them apart by order.
- `adb shell screenrecord` fails at 1344×2992 on the emulator; record it from
  the host with `adb -s emulator-5554 emu screenrecord start --time-limit N
  <file>.webm` (full resolution, 24 fps).
- Android's "show touches" is not captured by either recording.
- The owner's tablet (Lenovo TB373FU, 2944×1840) is Wi-Fi only. For wireless
  debugging the owner opens the pairing dialog and gives the six-digit code;
  `adb mdns services` finds the `_adb-tls-pairing` address, then `adb pair`
  and `adb connect` to the `_adb-tls-connect` port.
- The owner's Samsung A71 runs their real Virtual Deck over USB, so its keys
  trigger real actions on the PC (launching apps, shutting down, lights). Only
  the volume dial and the page arrows are harmless to press. Put any changed
  setting back afterwards.

## The PC

- A locked PC stops capture: desktop duplication fails with 0x80070005,
  display streaming stops and gdigrab errors. Record while the PC is unlocked.
  UI Automation keeps working while it is locked; mouse clicks and the display
  tiles (not in the UIA tree) do not.
- Do not minimise and restore the Secondo window with `ShowWindow`.
  Minimising hides it to the tray, and a raw `SW_RESTORE` then shows an empty
  translucent window. To clear a screen for a take, leave Secondo alone or
  move it to a monitor that is not recorded, and minimise only other apps on
  the recorded screens.
- Before a scripted drag, check the target display exists and the window is
  open; abort otherwise (a drag into a missing display snapped the window and
  opened Snap Assist).
- Drive the app with UI Automation: x:Name is the AutomationId (`StreamButton`,
  `PairButton`, `*DeviceComboBox`, `AddDisplayButton`). Make the helper
  per-monitor DPI aware (context -4) so coordinates are physical.
- To line up a PC recording with a phone recording, take both clocks: read the
  phone's with `adb shell date +%s.%N` around a round trip, log the phone's own
  time after each scripted input, and mark the PC recording with a known
  event, such as moving the pointer at a logged time.
