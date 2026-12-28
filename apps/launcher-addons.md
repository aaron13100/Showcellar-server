<!-- SlopTank modification notice: added or changed by SlopTank on 2026-12-28. -->
# Launcher add-ons

Showcellar's launchers support an optional first-run program and an optional menu
helper. A public build starts the server and shows its normal menu when these
programs are absent.

## First-run setup

| Launcher | Executable inside the installed program |
| --- | --- |
| macOS | `Showcellar.app/Contents/Resources/FirstRunSetup/setup` |
| Windows | `setup\setup.exe` |

- The launcher runs `setup before --data DIR --config DIR --cache DIR` before the
  server has ever been ready. The three folders exist. The launcher reads the
  network settings the program leaves. Exit `0` continues startup. Exit `3`
  returns to the welcome window or idle tray. Any other exit displays a startup
  error with the program's output. Choose Start to retry.
- The launcher runs `setup after` with the same arguments each time it observes
  the server become ready. It opens the library without waiting for the program.
  The launcher ends any earlier `after` instance first and logs a failure.
- Both commands receive `SLOPTANK_EXIT_WITH_PARENT=1` and own their windows. The
  launcher records their output in its logs. On macOS, the program follows the
  parent process and receives `SIGTERM` for Stop and Quit. On Windows, it exits
  when the launcher closes its standard input or Windows closes the pipe when
  the launcher exits.
- Windows Basic runs setup as the signed-in user. Windows Service runs it from
  the elevated tray, grants `NetworkService` access to the resulting profile, and
  starts the service. After first readiness the service can start with Windows.

## Menu extension

| Launcher | Executable and manifest |
| --- | --- |
| macOS | `Showcellar.app/Contents/Helpers/MenuExtension.app` and its `Info.plist` |
| Windows | `menu\menu.exe` and `menu\menu.json` |

- `SlopTankMenuItems` is an array of entries with `title` and `action` strings
  and an optional `needsServer` boolean, which defaults to `false`. The launcher
  reads it once at start and logs and skips entries missing a title or action.
- At launcher start, the helper's executable runs once without arguments.
- Choosing an item runs the helper with `<action>`, or with
  `<action> <library URL>` when `needsServer` is `true`.
- `needsServer` items appear directly under Open Library and are enabled when it
  is. Other items appear above Quit.
- If a previous process for that item is still running, the launcher ends it
  before starting another. A click that fails to launch shows the helper path
  and operating-system error. A launch failure during startup goes to the log.
  The helper owns its windows and reports errors after it starts.

On macOS, stage add-ons before signing them and then signing the containing app.
Personal builds can pass `--import-addon DIR` to the native recipe to run the
add-on's `build.py` into the staged `FirstRunSetup` folder. On Windows, add-ons
are staged under the installer payload before `makensis` runs.
