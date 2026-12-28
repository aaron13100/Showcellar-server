<!-- SlopTank modification notice: added or changed by SlopTank on 2026-12-28. -->
# Showcellar for Windows

Run `Showcellar-<version>-windows-x64.exe` on x64 Windows 10 or 11. Choose
**Basic** to run Showcellar when you sign in, or **Service** to run it without a
signed-in user. The tray opens the library on first startup and offers Start,
Stop, Open Library and Open Logs. In Basic mode, **Start with Windows** controls
whether the tray starts at sign-in. In Service mode, the Start menu shortcut
requests administrator permission so the tray can control the service.

The installer creates a firewall rule for private and domain networks. For other
computers at home to connect, set the Windows network profile to **Private** and
use this computer's IP address and the port shown by Open Library. Showcellar
chooses an available port from 8096 through 8196 on a new profile and retains the
saved network configuration. Windows GPU transcoding is untested by this project.

Pass `/S /MODE=Basic` or `/S /MODE=Service` to the installer for a silent install.
Basic needs a signed-in
Windows user with Explorer running. Programs are installed in
`%ProgramFiles%\Showcellar\Server` and the profile is in
`%ProgramData%\Showcellar\Server`. Run a newer installer to upgrade in the same
mode. Use **Installed apps** to remove Showcellar. The uninstaller keeps the
profile by default and offers to remove it interactively.

## Standalone ZIP

Extract the ZIP and open PowerShell in its top-level directory. This starts the
server, web player and bundled FFmpeg under your current account.

```powershell
.\jellyfin.exe --datadir "$env:LOCALAPPDATA\Showcellar\Portable" --webdir .\jellyfin-web --ffmpeg .\ffmpeg\ffmpeg.exe
```

Open `http://localhost:8096` and complete the web setup. Use Ctrl+C to stop the
server. The ZIP is intended for manual startup and configuration.

## Build and verification

The Windows installer workflow publishes the win-x64 server and builds the
pinned web client on Linux, stages the accepted Windows FFmpeg artifacts, and
runs `apps/windows/build-installer.py` and `makensis`. It uploads the installer,
standalone ZIP and matching source archives. It also runs both installation modes
on Windows alongside an installed Jellyfin server. Installed notices and
`sources.json` identify the components and the matching archives.

Both launchers use the same [setup and menu contracts](../launcher-addons.md).
The Windows installer and tray are adapted from
[jellyfin-server-windows](https://github.com/jellyfin/jellyfin-server-windows) under
its [MIT licence](LICENSE.jellyfin-server-windows.txt).
