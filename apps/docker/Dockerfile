# syntax=docker/dockerfile:1
# SlopTank modification notice: added or changed by SlopTank on 2026-12-29.
# Based on jellyfin/jellyfin-packaging docker/Dockerfile (GPL-3.0), commit 12a5fb713de032ee311b5ec9c2639293aa329665.
ARG NODE_VERSION=lts

FROM node:${NODE_VERSION}-trixie AS web
WORKDIR /src
ADD web.tar .
RUN npm ci --no-audit && npm run build:production

FROM node:${NODE_VERSION}-trixie AS server
ARG TARGETARCH
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 PATH="/opt/dotnet:${PATH}"
RUN apt-get update && apt-get install -y --no-install-recommends libicu76 python3 \
    && rm -rf /var/lib/apt/lists/* \
    && curl -fsSL --retry 3 https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh \
    && bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /opt/dotnet \
    && rm /tmp/dotnet-install.sh
WORKDIR /src
ADD server.tar .
RUN rid="linux-$TARGETARCH"; if [ "$TARGETARCH" = amd64 ]; then rid=linux-x64; fi; \
    dotnet publish Jellyfin.Server/SlopTank.Server.csproj -c Release -r "$rid" --self-contained true \
    --disable-build-servers -o /build/Server -p:DebugSymbols=false -p:DebugType=none
RUN python3 apps/macos/fetch-components.py --output /build/upstream

FROM debian:trixie-slim AS intel
ARG TARGETARCH
RUN --mount=type=bind,source=intel-opencl.sh,target=/intel-opencl.sh \
    mkdir -p /intel/debs /intel/source \
    && if [ "$TARGETARCH" = amd64 ]; then \
      apt-get update && apt-get install -y --no-install-recommends ca-certificates curl \
      && bash /intel-opencl.sh /intel; \
    fi

FROM debian:trixie-slim AS packages
ARG TARGETARCH
RUN --mount=type=bind,source=ffmpeg.deb,target=/jellyfin-ffmpeg8.deb \
    --mount=type=bind,from=intel,source=/intel/debs,target=/intel \
    export DEBIAN_FRONTEND=noninteractive \
    && set -- /jellyfin-ffmpeg8.deb \
    && if [ "$TARGETARCH" = amd64 ]; then set -- "$@" /intel/*.deb; fi \
    && apt-get update && apt-get upgrade -y \
    && apt-get install -y --no-install-recommends "$@" \
      ca-certificates curl openssl locales libicu76 libfontconfig1 libfreetype6 libjemalloc2 libdrm2 \
      fonts-wqy-zenhei fonts-wqy-microhei fonts-arphic-ukai fonts-arphic-uming \
      fonts-noto-cjk fonts-ipafont-mincho fonts-ipafont-gothic fonts-unfonts-core \
    && sed -i 's/^# en_US.UTF-8 UTF-8/en_US.UTF-8 UTF-8/' /etc/locale.gen && locale-gen \
    && mkdir -p /config /cache /media /usr/lib/jellyfin \
    && chmod 777 /config /cache \
    && ln -s "$(dpkg-query -L libjemalloc2 | sed -n '/\/libjemalloc\.so\.2$/p')" /usr/lib/jellyfin/libjemalloc.so.2 \
    && apt-get clean && rm -rf /var/lib/apt/lists/*

FROM packages AS debian-source
RUN --mount=type=bind,source=ffmpeg.deb,target=/ffmpeg.deb \
    --mount=type=bind,from=intel,source=/intel/debs,target=/intel \
    --mount=type=bind,source=debian-sources.sh,target=/debian-sources.sh \
    bash /debian-sources.sh

FROM server AS materials
ARG TARGETARCH SERVER_REF WEB_REF RELEASE_VERSION FFMPEG_RUN_ID
COPY server.tar web.tar /source/
COPY ffmpeg-sources/ /source/ffmpeg/
COPY --from=debian-source /debian-source /source/debian/
COPY --from=intel /intel/source /source/intel/
COPY --from=web /src/dist/LICENSE /src/dist/THIRD-PARTY-NOTICES.txt /licenses/
RUN --mount=type=bind,source=ffmpeg.deb,target=/ffmpeg.deb \
    python3 apps/docker/container-materials.py "$TARGETARCH" "$SERVER_REF" "$WEB_REF" "$RELEASE_VERSION" "$FFMPEG_RUN_ID"

FROM packages AS runtime
ARG SERVER_REF RELEASE_VERSION
ENV HEALTHCHECK_URL="http://localhost:8096/health" \
    DEBIAN_FRONTEND="noninteractive" \
    LC_ALL="en_US.UTF-8" LANG="en_US.UTF-8" LANGUAGE="en_US:en" \
    JELLYFIN_DATA_DIR="/config" JELLYFIN_CONFIG_DIR="/config/config" JELLYFIN_LOG_DIR="/config/log" \
    JELLYFIN_CACHE_DIR="/cache" XDG_CACHE_HOME="/cache" \
    JELLYFIN_WEB_DIR="/jellyfin/jellyfin-web" JELLYFIN_FFMPEG="/usr/lib/jellyfin-ffmpeg/ffmpeg" \
    JELLYFIN_BundledIntroSkipper__Path="/jellyfin/IntroSkipper" \
    MALLOC_TRIM_THRESHOLD_=131072 LD_PRELOAD="/usr/lib/jellyfin/libjemalloc.so.2" \
    NVIDIA_VISIBLE_DEVICES="all" NVIDIA_DRIVER_CAPABILITIES="compute,video,utility"
COPY --from=materials /build/Server /jellyfin
COPY --from=server /build/upstream/IntroSkipper /jellyfin/IntroSkipper
COPY --from=web /src/dist /jellyfin/jellyfin-web
COPY --from=materials /notices /usr/share/showcellar
LABEL org.opencontainers.image.source="https://github.com/aaron13100/Showcellar-server" \
    org.opencontainers.image.title="Showcellar" \
    org.opencontainers.image.revision="$SERVER_REF" org.opencontainers.image.version="$RELEASE_VERSION"
EXPOSE 8096
VOLUME ["/config", "/cache"]
ENTRYPOINT ["/jellyfin/jellyfin"]
HEALTHCHECK --interval=30s --timeout=30s --start-period=10s --retries=3 \
    CMD curl --noproxy localhost -Lk -fsS "$HEALTHCHECK_URL" || exit 1

FROM scratch AS source
ARG SERVER_REF RELEASE_VERSION
COPY --from=materials /source /source
COPY --from=materials /notices /usr/share/showcellar
LABEL org.opencontainers.image.source="https://github.com/aaron13100/Showcellar-server" \
    org.opencontainers.image.title="Showcellar corresponding source" \
    org.opencontainers.image.revision="$SERVER_REF" org.opencontainers.image.version="$RELEASE_VERSION"
