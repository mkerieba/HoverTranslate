# Changelog

All notable changes to **HoverTranslate** are documented here.
This project uses [Semantic Versioning](https://semver.org/):
`MAJOR.MINOR.PATCH` — tags are `vX.Y.Z`.

## [1.1.0] - 2026-12-14

### Added
- **Windows installer** (Inno Setup 6):
  - per-user installation in `%LOCALAPPDATA%\Programs\HoverTranslate`
    without administrator rights;
  - Start Menu shortcuts, optional desktop shortcut, and optional
    start-with-Windows shortcut;
  - standard uninstaller in **Apps & features**;
  - installer published as `HoverTranslate-Setup-X.Y.Z.exe` beside the portable ZIP.
- Arabic/English installer wizard with RTL support.

### Changed
- Release tooling now builds and uploads the portable ZIP, the Windows
  installer, and `update.json`; GitHub Actions installs Inno Setup automatically.
- Fixed UTF-8 handling in the release scripts and the release asset upload URL.

## [1.0.0] - 2026-12-13

### Added
- Offline English → Arabic dictionary with **87,365** entries.
- Offline scientific dictionary with **75,948** terms (physics, chemistry,
  biology, genetics, mathematics, astronomy, medicine, engineering, computing).
- Dictionary modes: **عام / علمي / عام + علمي** from the tray menu and settings.
- Touch-screen support (tap a word to translate).
- Splash screen, guided interactive walkthrough, and startup-with-Windows toggle.
- Resolution-aware settings window and tray menu (12pt base, scales with screen).
- Built-in GitHub release update system:
  - automatic check at startup and every 6 hours;
  - in-app update notification with **تحديث الآن** button;
  - one-click download, SHA-256 verification, in-place install, and restart.
