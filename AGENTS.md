# Secondo

A Windows 11 app and an Android receiver (Flutter, `mobile/`) that turn a
phone or tablet into a display, a virtual deck, a media panel or a touchpad.
`README.md` combines the product overview and developer/source guide for this
repository; the user-facing README synced to `Secondo-Release` lives in
`docs/release-readme/`.

## Where things are

- Architecture: `docs/ARCHITECTURE.md`. Building, deploying and versioning:
  `docs/BUILDING.md`.
- Design preferences and decisions: `docs/DESIGN.md`. Performance:
  `docs/PERFORMANCE.md`. Recording footage on devices: `docs/RECORDING.md`.
- Windows checks: `windows/tests/Secondo.DeckPreview`, run by scenario name.
  Receiver tests: `flutter test` in `mobile/`, with the Flutter SDK in
  `.tools/flutter`.

## Repositories

- Source lives in the private `blackCat18340/Secondo` (remote `origin`). The
  public `blackCat18340/Secondo-Release` holds only binaries,
  `THIRD_PARTY_NOTICES.md`, `assets/banner*.webp`, and the user-facing README
  copied from `docs/release-readme/`; no source code goes there.
- The product was renamed from ScreenBridge. Names that still say ScreenBridge
  on purpose: the old repository (remote `screenbridge`), the Codemagic
  integration name, the signing keystore `screenbridge-release.jks` and its
  alias, and the legacy-migration code (`LegacyDataMigration.cs`,
  `AndroidPairingService.LegacyPackageName`, the installer's
  `RemoveLegacyInstall`, old shortcut, Run, firewall and task names). Older
  installs depend on them.

## Requirements

- Display streaming runs at the device's native resolution; latency work
  keeps it.
- No paid services or subscriptions, and no vendor-cloud route where a local
  one exists (Smart Home in `docs/ARCHITECTURE.md`).
- A changed receiver needs a new build code in `mobile/pubspec.yaml` and
  `PackagedVersionCode`, even when the version name stays.

## Working here

- Renders and recordings meant for the owner go in `artifacts/`
  (git-ignored); report that path.
- Run the build scripts without redirecting stderr, and deploy through the
  installer rather than by copying build output (`docs/BUILDING.md`).
