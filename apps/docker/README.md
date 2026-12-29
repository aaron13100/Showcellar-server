<!-- SlopTank modification notice: added or changed by SlopTank on 2026-12-29. -->
# Showcellar container build and corresponding source

`Container Images` builds the Linux image and its corresponding-source image on
native amd64 and arm64 GitHub runners. The workflow reads the release version
and the exact web commit from `.github/workflows/macos-universal.yml`. It
normally builds both FFmpeg packages and retains their source inputs with the
run. The optional `ffmpeg_run_id` input reuses a successful retained build
after comparing its FFmpeg recipe, patches and source commits.

A preview run stages the qualified pair in private GHCR packages with
`candidate-<version>-<run-id>` tags. Both packages must already exist with
private visibility and grant the server repository Actions write access.
Check both packages' visibility before the first preview. GitHub can make
a new package public when a public repository's workflow creates it.

The release dispatch on `master` uses `publish` to apply the version tag
to the source and runtime images, followed
by `latest` on the runtime. Release and package visibility are managed by the
release operator. The corresponding source is kept at each version tag.

Each architecture carries its own `/usr/share/showcellar/sources.json` in
both images. It names the matching source image and records the commits and
SHA-256 hashes. To extract the corresponding source from a released version,
use the version from the manifest and select the architecture of the runtime.

```sh
docker pull --platform linux/amd64 ghcr.io/aaron13100/showcellar-source:<version>
container=$(docker create --platform linux/amd64 ghcr.io/aaron13100/showcellar-source:<version> /unused)
docker cp "$container:/source" ./showcellar-source
docker cp "$container:/usr/share/showcellar" ./showcellar-notices
docker rm "$container"
```

The `server.tar` and `web.tar` archives hold the tracked build inputs. The
workflow and Dockerfile in `server.tar` show how to rebuild both images from
those archives. `ffmpeg/` holds the package recipe, patches, build source and
dependency archives. The workflow's `ffmpeg` job uses the included upstream
build script and the original source pins. `debian/installed-packages.tsv`
records the installed binaries and source versions, and `debian/` has the
matching Debian source packages. On amd64, `intel/` has the Intel OpenCL
package versions and corresponding release archives. See
`managed-source-kit/REBUILD-AND-RELINK.txt` for the managed LGPL assemblies
and SQLite. Intro Skipper's source is included in
`intro-skipper-source.tar.gz`.
