#!/usr/bin/env bash
# SlopTank modification notice: added or changed by SlopTank on 2026-12-29.
trap 'printf "Container build-inputs failed at line %s: %s\n" "$LINENO" "$BASH_COMMAND" >&2' ERR
# allow-silent-exit: the ERR trap reports the failed command and line.
set -Eeuo pipefail

run_id=$1
release=.github/workflows/macos-universal.yml
web_ref=$(awk '$1 == "WEB_REF:" {print $2}' "$release")
version=$(awk '$1 == "RELEASE_VERSION:" {print $2}' "$release")
[[ "$web_ref" =~ ^[0-9a-f]{40}$ ]]
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]

if [[ -n "$run_id" ]]; then
    [[ "$run_id" =~ ^[1-9][0-9]*$ ]]
    commit=$(gh api "repos/$GITHUB_REPOSITORY/actions/runs/$run_id" |
        jq -er 'select(.conclusion == "success" and .path == ".github/workflows/docker.yml") | .head_sha')
    [[ "$commit" =~ ^[0-9a-f]{40}$ ]]
    work=$(mktemp -d "$RUNNER_TEMP/showcellar-ffmpeg-inputs.XXXXXX")
    raw="https://raw.githubusercontent.com/$GITHUB_REPOSITORY/$commit"
    workflow=.github/workflows/docker.yml
    pins=.github/workflows/ffmpeg-subtitles.yml
    for path in "$workflow" "$pins" apps/docker/ffmpeg-debian.patch apps/macos/ffmpeg-zvbi-subtitles-only.patch; do
        curl -fsSL --retry 3 "$raw/$path" -o "$work/${path##*/}"
    done
    ffmpeg_steps() { sed -n '/^  ffmpeg:/,$p' "$1" | sed -n '/^    steps:/,$p'; }
    ffmpeg_pins() { awk '$1 == "FF_SOURCE_COMMIT:" || $1 == "ZVBI_COMMIT:"' "$1"; }
    cmp <(ffmpeg_steps "$workflow") <(ffmpeg_steps "$work/docker.yml")
    cmp <(ffmpeg_pins "$pins") <(ffmpeg_pins "$work/ffmpeg-subtitles.yml")
    cmp apps/docker/ffmpeg-debian.patch "$work/ffmpeg-debian.patch"
    cmp apps/macos/ffmpeg-zvbi-subtitles-only.patch "$work/ffmpeg-zvbi-subtitles-only.patch"
    printf 'FFmpeg build %s at %s matches the current build inputs\n' "$run_id" "$commit"
fi
printf 'web_ref=%s\nversion=%s\nffmpeg_run_id=%s\n' "$web_ref" "$version" "$run_id" >>"$GITHUB_OUTPUT"
