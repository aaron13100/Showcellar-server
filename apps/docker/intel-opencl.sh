#!/usr/bin/env bash
# SlopTank modification notice: added or changed by SlopTank on 2026-12-29.
# Fetch the upstream x86 OpenCL packages and their corresponding release sources.
trap 'printf "Intel OpenCL fetch failed at line %s: %s\n" "$LINENO" "$BASH_COMMAND" >&2' ERR
# allow-silent-exit: the ERR trap reports the failed command and line.
set -Eeuo pipefail

download() {
    curl -fsSL --retry 3 --max-time 240 "$1" -o "$2"
}

release_source() {
    local repository=$1 tag=$2
    local archive="${repository##*/}-$tag.tar.gz"
    local url="https://codeload.github.com/$repository/tar.gz/refs/tags/$tag"
    download "$url" "source/$archive"
    printf '%s\t%s\n' "$archive" "$url" >>source/releases.tsv
}

# Versions from jellyfin-packaging docker/Dockerfile at 12a5fb713de032ee311b5ec9c2639293aa329665.
neo=26.35.39758.10
neo_legacy=24.35.30872.36
gmm=22.10.0
igc=2.41.5
igc_build=22716
igc_legacy=1.0.17537.24
compute=https://github.com/intel/compute-runtime/releases/download
compiler=https://github.com/intel/intel-graphics-compiler/releases/download

cd "$1"
for url in \
    "$compute/$neo/libigdgmm12_${gmm}_amd64.deb" \
    "$compute/$neo/intel-opencl-icd_${neo}-0_amd64.deb" \
    "$compute/$neo_legacy/intel-opencl-icd-legacy1_${neo_legacy}_amd64.deb" \
    "$compiler/v$igc/intel-igc-core-2_${igc}+${igc_build}_amd64.deb" \
    "$compiler/v$igc/intel-igc-opencl-2_${igc}+${igc_build}_amd64.deb" \
    "$compiler/igc-$igc_legacy/intel-igc-core_${igc_legacy}_amd64.deb" \
    "$compiler/igc-$igc_legacy/intel-igc-opencl_${igc_legacy}_amd64.deb"; do
    filename=${url##*/}
    download "$url" "debs/$filename"
    printf '%s\t%s\t%s\t%s\n' "$(dpkg-deb -f "debs/$filename" Package)" \
        "$(dpkg-deb -f "debs/$filename" Version)" "$(sha256sum "debs/$filename" | cut -d ' ' -f1)" "$url" \
        >>source/packages.tsv
done
release_source intel/gmmlib "intel-gmmlib-$gmm"
release_source intel/compute-runtime "$neo"
release_source intel/compute-runtime "$neo_legacy"
release_source intel/intel-graphics-compiler "v$igc"
release_source intel/intel-graphics-compiler "igc-$igc_legacy"
