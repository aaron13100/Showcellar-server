#!/usr/bin/env bash
# SlopTank modification notice: added or changed by SlopTank on 2026-12-29.
# Qualify the exact locally built runtime and source images before staging them.
trap 'printf "Container check failed at line %s: %s\n" "$LINENO" "$BASH_COMMAND" >&2' ERR
# allow-silent-exit: the ERR trap reports the failed command and line.
set -Eeuo pipefail

wait_for_setup() {
    local port health deadline=$((SECONDS + 240))
    while ((SECONDS < deadline)); do
        health=$(docker inspect -f '{{.State.Status}}/{{.State.Health.Status}}' "$container")
        case "$health" in
            running/healthy) break ;;
            exited/* | dead/* | running/unhealthy)
                printf 'Runtime reported %s\n' "$health" >&2
                return 1
                ;;
        esac
        sleep 2
    done
    test "$health" = running/healthy
    printf 'Runtime reported %s\n' "$health"
    port=$(docker inspect -f '{{(index (index .NetworkSettings.Ports "8096/tcp") 0).HostPort}}' "$container")
    local base="http://127.0.0.1:$port"
    curl -fsS --max-time 10 -H 'Accept: text/html' -H 'Sec-Fetch-Mode: navigate' \
        -H 'Sec-Fetch-Dest: document' "$base/web/index.html" >"$work/web.html"
    grep -qi '<title>Showcellar</title>' "$work/web.html"
    # Docker health can report HTTP 200 while the startup API is still returning 503.
    curl -fsS --retry 20 --retry-delay 2 --retry-max-time 60 --max-time 10 "$base/System/Info/Public" |
        jq -e '.StartupWizardCompleted == false'
    curl -fsS --max-time 10 "$base/Startup/Configuration" | jq -e 'has("UICulture")'
    printf 'Showcellar web shell and fresh setup configuration served\n'
}

verify_ffmpeg() {
    local ffmpeg=/usr/lib/jellyfin-ffmpeg/ffmpeg ffprobe=/usr/lib/jellyfin-ffmpeg/ffprobe
    docker exec "$container" "$ffmpeg" -hide_banner -buildconf 2>&1 | tee "$work/buildconf.txt"
    grep -qw -- '--enable-libzvbi' "$work/buildconf.txt"
    if grep -Ei 'fdk|nonfree' "$work/buildconf.txt"; then return 1; fi
    docker exec "$container" dpkg-query -W -f='${db:Status-Status}\t${Package}\n' >"$work/packages.txt"
    if grep -E '^installed[[:space:]]+libzvbi0' "$work/packages.txt"; then return 1; fi

    docker exec "$container" "$ffmpeg" -v error -f lavfi -i testsrc2=s=128x72:r=10 -t 1 -c:v mpeg4 /tmp/generated.avi
    docker exec "$container" "$ffmpeg" -v error -i /tmp/generated.avi -c:v libx264 /tmp/transcode.mp4
    local codec
    codec=$(docker exec "$container" "$ffprobe" -v error -show_entries stream=codec_name -of csv=p=0 /tmp/transcode.mp4)
    test "$codec" = h264
    printf 'Software transcode produced %s\n' "$codec"

    local fixture=https://samples.ffmpeg.org/ffmpeg-bugs/trac/ticket2086/teletextsubtitles.ts
    local bytes=$((12 * 1024 * 1024 / 188 * 188))
    curl -fsSL --retry 2 --max-time 180 --range "0-$((bytes - 1))" "$fixture" -o "$work/teletext.ts"
    (cd "$work" && sha256sum -c <<<'88ff1e858c8ec6de24714948606228941bb0188f7be0c8ef64f267634d056942  teletext.ts')
    docker cp "$work/teletext.ts" "$container:/tmp/teletext.ts"
    docker exec "$container" "$ffmpeg" -v error -txt_page subtitle -txt_format text -i /tmp/teletext.ts \
        -map 0:s:0 -c:s srt -f srt - >"$work/teletext.srt"
    local cues
    cues=$(grep -c -- '-->' "$work/teletext.srt")
    printf 'Teletext decoded %s cues\n' "$cues"
    test "$cues" -eq 6
}

verify_materials() {
    docker exec "$container" test -x /jellyfin/svg-rasterizer/svg-rasterizer
    docker exec "$container" test -s /jellyfin/IntroSkipper/IntroSkipper.dll
    docker cp "$container:/usr/share/showcellar" "$work/runtime-notices"
    docker cp "$source_container:/usr/share/showcellar" "$work/source-notices"
    diff -r "$work/runtime-notices" "$work/source-notices"
    local file
    for file in GPL-2.0.txt GPL-3.0.txt IntroSkipper-LICENSE Server-THIRD-PARTY-NOTICES.txt SVG-THIRD-PARTY-NOTICES.txt Web-THIRD-PARTY-NOTICES.txt; do
        test -s "$work/runtime-notices/$file"
    done
    docker cp "$source_container:/source/debian/installed-packages.tsv" "$work/source-packages.tsv"
    test -s "$work/source-packages.tsv"
    docker cp "$source_container:/source/managed-source-kit/REBUILD-AND-RELINK.txt" "$work/relink.txt"
    grep -q /jellyfin/BDInfo.dll "$work/relink.txt"
    jq -e --arg arch "$arch" --arg version "$version" '
        .architecture == $arch and .version == $version and
        .sourceImage == ("ghcr.io/aaron13100/showcellar-source:" + $version) and
        ([.server.commit, .web.commit] | all(test("^[0-9a-f]{40}$"))) and
        ([.server.sha256, .web.sha256, .ffmpeg.sha256, .introSkipper.sha256] | all(test("^[0-9a-f]{64}$")))
    ' "$work/runtime-notices/sources.json"
    printf 'Runtime notices and matching source manifest verified\n'
}

cleanup() {
    local status=$?
    if [[ -n "$container" ]]; then
        if ((status != 0)); then docker logs "$container"; fi
        docker rm -fv "$container" >/dev/null
    fi
    if [[ -n "$source_container" ]]; then docker rm -v "$source_container" >/dev/null; fi
}

runtime=$1 source=$2 arch=$3 version=$4
work=$(mktemp -d "${TMPDIR:-/tmp}/showcellar-smoke.XXXXXX")
container=""
source_container=""
trap cleanup EXIT
test "$(docker image inspect -f '{{.Os}}/{{.Architecture}}' "$runtime")" = "linux/$arch"
test "$(docker image inspect -f '{{.Os}}/{{.Architecture}}' "$source")" = "linux/$arch"
container=$(docker run -d -p 127.0.0.1::8096 "$runtime")
source_container=$(docker create "$source" /unused)
wait_for_setup
verify_ffmpeg
verify_materials
