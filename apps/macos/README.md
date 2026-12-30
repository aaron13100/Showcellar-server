<!-- SlopTank modification notice: added or changed by SlopTank on 2026-11-04, 2026-11-05, 2026-11-11, 2026-11-15, 2026-12-21, 2026-12-23, 2026-12-24, 2026-12-27. -->
# Showcellar for macOS

Showcellar uses one Mac download for Intel and Apple chips (M1 or later), targeting
macOS 14 or later. This matches [.NET 10's supported macOS range](https://learn.microsoft.com/en-us/dotnet/core/install/macos#supported-versions).
The Swift launcher targets macOS 12. The universal candidate also passed its
installed-app smoke on an Intel Mac running macOS 12.7.6. That is a tested
configuration; the vendor-supported baseline remains macOS 14. Native Apple-chip
and macOS 15 execution must pass the GitHub workflow before a public release.
Local candidates are not public downloads.

Install by opening the DMG, dragging Showcellar to Applications, opening it and
choosing Start Showcellar. Browser setup creates the administrator and library.
The public app includes its server, web client, FFmpeg, SVG converter and Intro
Skipper. The server is self-contained. Compatible media can direct-play after
ingestion. The server log reports playback preparation unavailable when there is
no installed worker.

The universal Swift launcher selects one runtime through `MacOSRuntime.swift`.
Each architecture has its own .NET/SVG runtime. Static FFmpeg and
ffprobe are merged with `lipo`; architecture-neutral content is stored once:

```text
Showcellar.app/Contents/
  MacOS/SlopTank                         # x86_64 + arm64
  Resources/
    Runtimes/osx-x64/Server
    Runtimes/osx-arm64/Server
    Web/
    ffmpeg/{ffmpeg,ffprobe}              # x86_64 + arm64
    IntroSkipper/
    AppIcon.icns
    MenuBarTemplate{,@2x}.png
  SharedSupport/ReleaseMaterials/
```

### Icons and disk image window

`art/` holds the app icon (`AppIcon.icns`), the menu bar template images, the disk
image background and its Finder layout (`dmg-window.dsstore`, copied into the
image as `.DS_Store`). `assemble-app.py` and `package-dmg.py` read them from the
`art/` folder beside each script, so keep it beside them.

The five built files come from the SVG sources. `art/render-art.py` regenerates
them on a Mac with Google Chrome, ImageMagick and, in a temporary virtual
environment, the `ds_store` and `mac_alias` packages. The layout file records the
app name, the volume name and the icon positions: run the script again after
changing any of them, and eject any mounted disk image with that volume name first.

Each Server includes its standalone SVG converter. The launcher supplies the shared
plugin directory through `JELLYFIN_BundledIntroSkipper__Path`. The server's normal plugin
loader copies Intro Skipper 12.0.8.0 into a new profile, enabling automatic
new-media analysis and settled-season reanalysis. At startup it also upgrades the
active 12.0.4.0 copy shipped in Showcellar 0.2.0 if its DLL matches the shipped
SHA-256. Settings and saved segments stay in the profile. Disabled, removed,
modified and other versions are left alone.

Build from the public Showcellar-server repository with Xcode command line tools,
.NET 10, Python 3.12 and a current Node.js LTS with npm. On each matching native Mac, choose a new output directory
and run the native recipe.

```sh
python3 apps/macos/build-native.py --rid osx-x64 --output build/osx-x64
# On the Apple-chip Mac, use --rid osx-arm64 and its own new output directory.
```

`build-native.py` uses self-contained `dotnet publish` (including SVG) and
Swift, with fixed command deadlines and normal priority.
`fetch-components.py` verifies the pinned Intro Skipper source archive hash.
The upstream binary requires Jellyfin 12.4. The script builds the tagged source
with Jellyfin 12.0.0 and UTF.Unknown 2.6.0 to match the server, retaining EF Core
SQLite 10.0.11. It uses npm to run pnpm 10 for the embedded dashboard. To rebuild
just the plugin, run `python3 apps/macos/fetch-components.py --output build/plugin`
and use `build/plugin/IntroSkipper` as the plugin directory below.

FFmpeg is
built separately from the pinned source by `.github/workflows/ffmpeg-subtitles.yml`;
the universal workflow downloads both architecture artifacts from its fixed run,
checks their source pins and binary hashes, and packages the corresponding-source
kit separately from the app. Runtime-pack licence texts remain under each publish's
`licenses/<NuGetPackageId>/`. The optional `stage-server.py` validates/copies a
completed publish and can select a separately built SVG converter; it never
constructs another .NET runtime.

Merge the two launcher slices and FFmpeg/ffprobe pairs with `lipo -create`, then
ad-hoc sign the merged binaries before local execution. Assemble completed inputs:

```sh
python3 apps/macos/assemble-app.py \
  --launcher-binary build/universal/SlopTank \
  --runtime osx-x64=build/osx-x64 \
  --runtime osx-arm64=build/osx-arm64 \
  --web-dir build/web \
  --ffmpeg-dir build/universal/ffmpeg \
  --intro-skipper-plugin build/IntroSkipper \
  --release-materials-dir build/materials \
  --version 0.1.0 --build-number 1 \
  --output build/Showcellar.app
python3 apps/macos/package-dmg.py --app build/Showcellar.app --output build/Showcellar.dmg
python3 apps/macos/smoke-installed-app.py --dmg build/Showcellar.dmg --work-dir build/smoke --timeout-seconds 1800
```

That local command runs the noninteractive backend/API smoke. The installed-smoke
workflow adds `--gui-acceptance` inside its authorized macOS guest to exercise the
native welcome and browser screens with a pinned browser driver.

Assembly refuses an existing output, incomplete inputs, overlapping paths and
escaping component symlinks. It copies prebuilt components rather than qualifying
them. Verify the native slices before assembly. The macOS adapter requires both
Mac runtime IDs.

Personal builds may supply `--preparation-addon DIR` to the native recipe,
using the private add-on directory that contains its `build-runtime.py`,
PyInstaller spec and notices. The recipe runs that program to write the
`Preparation` directory. Use PyInstaller 6.22.3, guessit 3.8.0 and
charset-normalizer 3.4.4 in the build interpreter for that option. The assembler
validates and includes a
`Preparation` directory when supplied. The public workflow accepts worker-free
native inputs.

`.github/workflows/macos-universal.yml` in Showcellar-server builds native components
on `macos-15-intel` and `macos-15` (Apple chip), builds the pinned public Showcellar
web source, retrieves the two checked FFmpeg source-build artifacts, assembles one
app/DMG plus its corresponding-source kit, and smokes that same installed image on both
runner types. Push the pinned public web commit first; pushing the server's
`release-universal` branch then starts the workflow automatically. Manual dispatch
is available after the workflow reaches the default branch. The smoke uses an isolated
profile/port and a clip generated with the bundled FFmpeg. On each macOS runner it
starts from a fresh default home, uses the native welcome window's Start button,
completes the real browser setup and library screens, and confirms decoded video
playback of the fixture the server lists at its exact path, both in the browser and
in the server's own session and play-count records. It then quits and replaces the
app with the same candidate, confirming the server identity, profile, account,
library and media remain available. A second fresh home exercises
the welcome window's optional empty-folder chooser and verifies the selected data
root and bookmark survive relaunch. These are first-release and same-version
replacement checks; they do not claim an older-to-newer upgrade. The smoke also
checks HTTP 206 bytes, installed SVG conversion and authenticated PlaybackInfo
for the worker-free app. For an older or personal app with a worker, the smoke
checks its end-of-input response, conversion of an incompatible clip and
retention of the original. Outputs are workflow artifacts only, with no release or tag. Ad-hoc
signing permits native execution;
Developer ID signing, notarization and exact-component source/licence clearance
remain requirements for public distribution.

### Menu extension

A bundled helper app may add items to the menu-bar menu. The launcher looks for
exactly one, at `Showcellar.app/Contents/Helpers/MenuExtension.app`. The public
build has none, so it gets no extra items.

- The helper's `Info.plist` key `SlopTankMenuItems` is an array of dictionaries:
  `title` (string), `action` (string) and `needsServer` (boolean, default
  false). The launcher reads it once at start. An entry without a title or an
  action is logged and skipped.
- At launcher start the helper's executable is run once with no arguments.
- Choosing an item runs it with `<action>`, or `<action> <library URL>` when
  `needsServer` is true.
- A `needsServer` item appears directly under Open Library and is enabled exactly
  when Open Library is. The other items form one group above Quit.
- Choosing an item first ends the process that item started before, if it is
  still running, then starts a new one.
- A failure to run it on a click is shown with the executable's path and the
  underlying error. A failure at launcher start is logged. The helper owns its
  windows and reports its own errors after that.

Staging a helper is a separate step after assembly. Sign the helper, then the
app, and verify the result with `codesign --verify --deep --strict`.

### First-run setup

A bundled program may prepare a new library before the server starts for the
first time. The launcher looks for it at
`Showcellar.app/Contents/Resources/FirstRunSetup/setup`, a regular executable file.
The public build has none, so its server starts directly.

- `setup before --data DIR --config DIR --cache DIR` runs when Start is chosen
  while the server has never been ready. The three folders exist, and the
  launcher has not yet written any network settings, so it uses the ones the
  program leaves. Exit 0 starts the server. Exit 3 returns to the welcome window.
  Any other exit is shown as a failure to start, with the program's output. A
  retry runs it again. Stop and Quit send it SIGTERM.
- `setup after` with the same arguments runs each time the server has become
  ready. The launcher does not wait for it; a failure is only logged. An earlier
  one that is still running is ended first.
- Both get `SLOPTANK_EXIT_WITH_PARENT=1`: the program ends by itself when the
  launcher is gone. Their output goes to the server log.

The program owns its windows. Staging and signing it follow the same steps as a
menu extension. Personal builds may supply `--import-addon DIR` to the native
recipe: its `build.py` writes the program into the staged `FirstRunSetup` folder.

Profiles live outside the app, by default in the user's Application Support
folder. Before first startup an empty data folder may be selected; existing files
are never moved. A private profile identity and matching markers bind the chosen
folder and separate permalink-authority directory. Corrupt configuration,
mismatched markers or inaccessible folders stop startup without creating another
profile. Only the folder bookmark is stored in UserDefaults. After successful
startup the location is fixed; reauthorization retains the same folder.

The launcher chooses an available HTTP port from 8096 to 8196 for a new profile
and preserves saved network settings. It checks and opens the library over plain
HTTP at the address the server listens on; a server that requires HTTPS redirects
the browser itself but answers this Mac's readiness checks directly. Child temporary files use the
profile's private cache. A starting server may stay silent for a ten-minute
load-scaled limit; while it answers that it is starting, as during a library
upgrade, the launcher keeps waiting. A server that exits first is reported with
its last fatal log line. HTTP requests and the outer smoke retain fixed deadlines. The server owns its data
directory through a lifetime .NET file lease and removes a retained SQLite
migration-lock row only under that lease. Normal Quit allows 60 seconds for server
shutdown. A server that is still starting ends only between two library upgrade
steps, so while it answers that it is starting, Quit and Stop say so and wait
for it without a limit; the next start does the remaining steps. Upgrade means Quit, replace the app and reopen it. Removing the app
retains the profile and media; no data-removal command is provided.
