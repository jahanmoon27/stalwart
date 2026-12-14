# Stalwart for Windows (unofficial build)

One installer, `StalwartSetup.exe`, that sets up the [Stalwart](https://stalw.art) mail server on a Windows 11 laptop,
plus **Stalwart Control**, a tray app to manage it. This is an unofficial personal build, not made by Stalwart Labs.

## Download and install

1. Open this repository's **Releases** page and download `StalwartSetup.exe` from the newest `win-v…` release.
2. Run it. Windows SmartScreen may warn because the file is not code-signed: choose **More info**, then **Run anyway**.
3. Choose the install folder, the **mail data folder** and the **backup folder**.
4. After install, Stalwart Control opens and shows a temporary admin password.
   Click **Open setup wizard** (`http://mail.local:8080/admin`) and finish Stalwart's setup.

## What gets installed

| Part | Where |
|---|---|
| `stalwart.exe` (built from the official release source) | `<install folder>\bin` |
| Windows service **Stalwart** (WinSW wrapper, restarts on failure) | `<install folder>\service` |
| Stalwart Control tray app | `<install folder>\StalwartControl.exe` |
| Mail, accounts, settings, logs | the data folder you picked (`etc`, `db`, `logs`) |
| Backups (`stalwart-backup-YYYYMMDD-HHMMSS.zip`) | the backup folder you picked |
| Firewall rule for ports 25, 465, 587, 993, 443 | Windows Defender Firewall |
| `127.0.0.1 mail.local` | `C:\Windows\System32\drivers\etc\hosts` |

The admin page on port 8080 is **not** opened in the firewall, so only this laptop can reach it.

## Stalwart Control

Tray icon (left-click opens it, right-click for Start / Stop / Backup now / Exit) and a Settings window with:

- **Server on**, **Run in background**, **Start with Windows**, **Show tray icon at startup**, **Efficient mode**
- **Keep laptop awake** (on AC power, ignores lid close) and **Warn when on battery**
- **Backup**: Off / Twice a day / Daily / Weekly / Monthly, keep newest N, Backup now, Restore
- **Folders**: open, move the data folder, change the backup folder
- **Local address**: `mail.local` or `mail.localhost`, admin port
- **Dynamic DNS (Dynu)**: keeps your Dynu hostname on your current home IP (password stored in Windows Credential Manager)
- **Usage**: live CPU, RAM, uptime, data and backup size with a 2-minute graph (only while the window is open)

## How builds work

| Workflow | When | What |
|---|---|---|
| `Windows / Monthly sync` | 1st of every month, or run by hand | Syncs this fork with `stalwartlabs/stalwart`; if a new Stalwart release exists, builds and publishes the installer |
| `Windows / Build installer` | Run by hand | Builds `stalwart.exe` from a release tag, the tray app and `StalwartSetup.exe`, then publishes a `win-v…` release |

Syncing upstream changes to workflow files needs a token with the `workflow` scope. If the monthly sync warns
about this, add a repository secret named `SYNC_TOKEN`, or click **Sync fork** on GitHub.

## Files

- `app/`: Stalwart Control (.NET Framework 4.8 + WebView2; the UI uses Stalwart's design tokens)
- `installer/StalwartSetup.iss`: Inno Setup script
- `scripts/setup.ps1`: service, firewall, hosts entry, startup tasks (install/uninstall)
- `scripts/backup.ps1`: backup used by the schedule and by "Backup now"
- `assets/logo-mark.svg`: the Stalwart logo mark, used for the app icon

Stalwart is © Stalwart Labs and licensed under AGPL-3.0 (see `LICENSES`).
