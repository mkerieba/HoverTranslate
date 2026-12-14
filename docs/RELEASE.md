# Release Standard — HoverTranslate

This document is the single source of truth for versioning and publishing
HoverTranslate releases. Every development change that is shipped must follow it.

## 1. Versioning

- Format: **Semantic Versioning** `MAJOR.MINOR.PATCH`.
- Tags: **`vX.Y.Z`** (for example `v1.0.0`, `v1.1.0`, `v1.1.1`).
- The version is stored in three places and must always match:
  1. `VERSION` file.
  2. `UpdateConfig.CurrentVersion` in `HoverTranslate.cs`.
  3. Assembly attributes `AssemblyVersion` / `AssemblyFileVersion` /
     `AssemblyInformationalVersion`.
- Use the bump rules:
  - **MAJOR** — incompatible changes.
  - **MINOR** — new features/options (dictionary modes, UI features).
  - **PATCH** — fixes, text changes, small improvements.

## 2. Required release assets

Every GitHub release must contain exactly these assets:

| Asset | Description |
|---|---|
| `HoverTranslate-vX.Y.Z.zip` | Portable app folder (exe, dictionaries, icon, docs) |
| `HoverTranslate-Setup-X.Y.Z.exe` | Windows installer (Inno Setup 6, per-user) |
| `update.json` | Machine-readable update manifest used by the app |

Release title: `HoverTranslate vX.Y.Z`
Release tag: `vX.Y.Z`
The release must be marked **latest** (not a draft/prerelease) for the app to
see it at `releases/latest`.

## 3. update.json schema

```json
{
  "version": "1.0.1",
  "tag": "v1.0.1",
  "notes": "Short release notes shown in the update notification",
  "asset": "HoverTranslate-v1.0.1.zip",
  "url": "https://github.com/mkerieba/HoverTranslate/releases/download/v1.0.1/HoverTranslate-v1.0.1.zip",
  "sha256": "lowercase-hex-sha256-of-the-zip",
  "size": 1234567,
  "installer": "HoverTranslate-Setup-1.0.1.exe",
  "installer_url": "https://github.com/mkerieba/HoverTranslate/releases/download/v1.0.1/HoverTranslate-Setup-1.0.1.exe",
  "installer_sha256": "lowercase-hex-sha256-of-the-installer",
  "installer_size": 3456789
}
```
The in-app updater uses the ZIP fields. The `installer*` fields are for the
release page and for users who want to install the app fresh.

The app reads:
`https://github.com/mkerieba/HoverTranslate/releases/latest/download/update.json`

For local testing you can override the URL with the environment variable
`HOVERTRANSLATE_UPDATE_URL` (for example a local HTTP server).

## 4. Standard release steps

### Automated (recommended)

1. Make and test the changes.
2. Update `CHANGELOG.md` under `## [Unreleased]` or prepare the notes text.
3. Run:
   ```powershell
   .\tools\release.ps1 -Bump patch -Notes "إصلاح ..." -Push
   ```
   The script bumps the version, updates all version fields and the changelog,
   builds the portable ZIP, the Windows installer, and `update.json`, commits,
   tags, pushes, and creates the GitHub release with all three assets.
   It requires Inno Setup 6 (`ISCC.exe`); CI installs it automatically.
4. Wait for the GitHub Actions workflow (`.github/workflows/release.yml`) or the
   script to finish, then verify the release page contains the two assets.

### Manual / CI

1. Bump the version (or set `-Version`).
2. Run `.\tools\build-release.ps1 -Version 1.0.1 -Notes "..."`.
   The script also compiles `HoverTranslate-Setup-1.0.1.exe` when Inno Setup 6
   is installed.
3. Commit and tag:
   ```powershell
   git add -A
   git commit -m "Release v1.0.1"
   git tag v1.0.1
   git push origin main --tags
   ```
4. The tag triggers the release workflow. It installs Inno Setup, builds the
   same three assets, and creates the release.

## 5. What the app does

- Checks the latest manifest at startup (after ~8 seconds) and every 6 hours.
- Compares `update.json.version` with `UpdateConfig.CurrentVersion`.
- Shows an in-app notification with a **تحديث الآن** button and a tray balloon.
- Adds **تحديث إلى الإصدار X** to the tray menu.
- On confirmation: downloads the ZIP, verifies SHA-256, replaces the app files
  in place (the running exe is renamed to `.old`), restarts the app, and cleans
  the `.old` file on the next launch.
- The user's `HoverTranslate.ini` settings are never overwritten.
- The **installer** is for a fresh installation or a manual reinstall. Once the
  app is installed, the in-app updater uses the portable ZIP, so updates work
  without administrator rights because the installer targets
  `%LOCALAPPDATA%\Programs\HoverTranslate`.

## 6. Security rules

- Always publish over HTTPS.
- Always include `sha256` in `update.json`; the app refuses a mismatch.
- Never commit tokens or private keys. Use `GITHUB_TOKEN` in CI or a local
  environment variable (`GITHUB_TOKEN`) for manual publishing.
- The installer is unsigned unless you add a code-signing certificate. Windows
  SmartScreen may warn on first run; sign `HoverTranslate-Setup-*.exe` before
  broad distribution if possible.
- Do not mark a release as latest until all three assets have been tested.
