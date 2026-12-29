#!/usr/bin/env bash
# SlopTank modification notice: added or changed by SlopTank on 2026-12-29.
# Retain the source of each package in the installed Debian runtime.
trap 'printf "Debian source capture failed at line %s: %s\n" "$LINENO" "$BASH_COMMAND" >&2' ERR
# allow-silent-exit: the ERR trap reports the failed command and line.
set -Eeuo pipefail

mkdir /debian-source
cd /debian-source
dpkg-query -W -f='${db:Status-Status}\t${binary:Package}\t${Version}\t${source:Package}\t${source:Version}\n' |
    awk -F '\t' '$1 == "installed" { print $2 "\t" $3 "\t" $4 "\t" $5 }' | sort >installed-packages.tsv

# FFmpeg and Intel sources are collected separately from their original build inputs.
shopt -s nullglob
for package in /ffmpeg.deb /intel/*.deb; do
    dpkg-deb -f "$package" Package
done >external-packages.txt
awk -F '\t' 'NR == FNR { external[$1] = 1; next }
    { binary = $1; sub(/:.*/, "", binary) }
    !(binary in external) { print $3 "=" $4 }' external-packages.txt installed-packages.tsv |
    sort -u >debian-source-versions.txt
test -s debian-source-versions.txt

sed -i 's/^Types: deb$/Types: deb deb-src/' /etc/apt/sources.list.d/debian.sources
apt-get update
xargs -r apt-get source --download-only --only-source <debian-source-versions.txt
sources=(./*.dsc)
test "${#sources[@]}" = "$(wc -l <debian-source-versions.txt | tr -d ' ')"
