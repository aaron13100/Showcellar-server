#!/usr/bin/env bash
# SlopTank modification notice: added or changed by SlopTank on 2026-12-29.
trap 'printf "Container registry failed at line %s: %s\n" "$LINENO" "$BASH_COMMAND" >&2' ERR
# allow-silent-exit: the ERR trap reports the failed command and line.
set -Eeuo pipefail

: "${IMAGE:?Set IMAGE to the runtime GHCR repository}"

require_private_packages() {
    if [[ "${PUBLISH:-}" == true ]]; then return; fi
    local image package visibility
    for image in "$IMAGE" "$IMAGE-source"; do
        package=${image#ghcr.io/}
        visibility=$(gh api "users/${package%%/*}/packages/container/${package#*/}" --jq .visibility) ||
            visibility=unavailable
        if [[ "$visibility" != private ]]; then
            printf 'Preview requires an existing private GHCR package. Visibility for %s: %s.\n' \
                "$image" "${visibility:-unavailable}" >&2
            return 1
        fi
        printf 'Verified existing private GHCR package %s\n' "$image"
    done
}

assemble() {
    local tag="candidate-$VERSION-$GITHUB_RUN_ID" image
    local build="build-$GITHUB_RUN_ID"
    if [[ "${PUBLISH:-}" == true ]]; then tag=$VERSION; fi
    for image in "$IMAGE-source" "$IMAGE"; do
        docker buildx imagetools create -t "$image:$tag" "$image:$build-amd64" "$image:$build-arm64"
        docker buildx imagetools inspect --raw "$image:$tag" | jq -e '
            [.manifests[] | .platform.os + "/" + .platform.architecture] | sort == ["linux/amd64", "linux/arm64"]
        '
        docker buildx imagetools inspect "$image:$tag"
        printf '\n- %s:%s\n' "$image" "$tag" >>"$GITHUB_STEP_SUMMARY"
    done
    if [[ "${PUBLISH:-}" == true ]]; then
        docker buildx imagetools create -t "$IMAGE:latest" "$IMAGE:$VERSION"
    fi
}

case "$1" in
    preflight) require_private_packages ;;
    assemble) assemble ;;
    *)
        printf 'Usage: %s preflight|assemble\n' "$0" >&2
        exit 2
        ;;
esac
