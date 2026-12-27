#!/usr/bin/env bash
# SlopTank modification notice: added or changed by SlopTank on 2026-12-27.
# Called with bash -e from the Windows FFmpeg workflow after upstream build.sh.
set -Euo pipefail
trap 'printf "Source collection failed at line %s: %s\n" "$LINENO" "$BASH_COMMAND" >&2' ERR

ffmpeg=$1
output=$2
source_dir=$output/source

fail() {
    printf '%s\n' "$*" >&2
    exit 1
}

archive_recipe() {
    local recipe=$1
    local name=${recipe##*/}
    local destination=$source_dir/recipes/$name
    local archives

    printf 'Archiving source for %s\n' "$name"
    mkdir -p "$destination"
    (cd "$recipe" && MINGW_ARCH=clang64 SRCPKGDEST="$destination" makepkg-mingw --allsource --holdver --skippgpcheck)
    archives=("$destination"/*.src.tar.*)
    [[ ${#archives[@]} == 1 && -s ${archives[0]} ]] || fail "Expected one source archive for $name"
    printf '%s\t%s\n' "$name" "${archives[0]#"$source_dir/"}" >>"$source_dir/built-recipes.tsv"
}

archive_git_checkouts() {
    local recipe=$1
    local name=${recipe##*/}
    local checkout relative commit archive

    # Preparation fetches submodules and extra Git dependencies outside source=().
    find "$recipe/src" -name .git -print0 -prune |
        while IFS= read -r -d '' checkout; do
            checkout=${checkout%/.git}
            relative=${checkout#"$recipe/src/"}
            commit=$(git -C "$checkout" rev-parse HEAD)
            archive=git/$name/$relative.tar.gz
            mkdir -p "$source_dir/${archive%/*}"
            git -C "$checkout" archive --format=tar.gz --prefix="${checkout##*/}/" "$commit" >"$source_dir/$archive"
            printf '%s\t%s\t%s\t%s\n' "$name" "$relative" "$commit" "$archive" >>"$source_dir/git-checkouts.tsv"
        done
}

static_link_inputs() {
    # The upstream script's final make follows all recipe builds and configure.
    awk '
        /^\+ make -j[0-9]+ V=1/ { ffmpeg = 1 }
        ffmpeg && /^[[:alnum:]_.-]+: Reading / {
            sub(/^[[:alnum:]_.-]+: Reading /, "")
            sub(/\r$/, "")
            if (tolower($0) ~ /\.(a|lib|o|obj)$/) print
        }
    ' "$output/build.log" | sort -u
}

archive_msys2_source() {
    local path=$1
    local owner version pkgbase archive
    owner=$(pacman -Qqo "$path")
    read -r owner version < <(pacman -Q "$owner")
    pkgbase=$(awk '$0 == "%BASE%" { getline; print; exit }' "${pacman_db%/}/local/$owner-$version/desc")
    [[ -n $pkgbase ]] || fail "Missing package base for $owner $version"
    # MSYS2 replaces the epoch separator in source archive filenames.
    archive=msys2/$pkgbase-${version/:/\~}.src.tar.zst
    if [[ ! -s $source_dir/$archive ]]; then
        local filename=${archive##*/}
        curl --fail --location --retry 3 --output "$source_dir/$archive" \
            "https://mirror.msys2.org/mingw/sources/${filename//+/%2B}"
        # MSYS2's official source package includes the packaging recipe and inputs.
        tar -tf "$source_dir/$archive" | awk '/(^|\/)PKGBUILD$/ { recipe = 1 } END { exit !recipe }'
    fi
    printf '%s\t%s\t%s\t%s\n' "$path" "$owner" "$version" "$archive" >>"$source_dir/msys2-packages.tsv"
}

: >"$source_dir/built-recipes.tsv"
: >"$source_dir/git-checkouts.tsv"
for recipe in "$ffmpeg"/msys2/PKGBUILD/*; do
    [[ -f $recipe/PKGBUILD ]] || continue
    archive_recipe "$recipe"
    archive_git_checkouts "$recipe"
done
test -s "$source_dir/built-recipes.tsv"

static_link_inputs >"$source_dir/link-inputs.txt"
[[ -s $source_dir/link-inputs.txt ]] || fail "No static linker inputs were recorded"
pacman_db=$(pacman-conf DBPath)
mkdir -p "$source_dir/msys2"
: >"$source_dir/msys2-packages.tsv"
# build.sh and the fontconfig and libvpx recipes copy these prebuilt libraries
# into the recipe prefix. Include the MinGW headers used by the build as well.
for path in /clang64/lib/{libc++,libunwind,libintl,libpthread}.a /clang64/include/_mingw.h; do
    archive_msys2_source "$path"
done
cd "$ffmpeg" || fail "Could not enter FFmpeg tree: $ffmpeg"
while IFS= read -r path; do
    case "$path" in
    [A-Za-z]:*) path=$(cygpath -u "$path") ;;
    esac
    path=$(realpath -ms -- "$path")
    case "$path" in
    /clang64/ffbuild/* | "$ffmpeg"/*) ;; # Sources are in the recipe or FFmpeg archives.
    /clang64/* | /usr/*) archive_msys2_source "$path" ;;
    *) fail "Unaccounted static linker input: $path" ;;
    esac
done <"$source_dir/link-inputs.txt"
sort -u -o "$source_dir/msys2-packages.tsv" "$source_dir/msys2-packages.tsv"
