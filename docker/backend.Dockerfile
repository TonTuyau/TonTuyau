# syntax=docker/dockerfile:1
# TonTuyau backend: the API and the `tontuyau` command line (QA13-6). Built from the repository's root:
#   docker build -f docker/backend.Dockerfile -t ghcr.io/tontuyau/tontuyau-backend:dev .
# Only backend/src and the build settings are copied (.dockerignore keeps .env, dev-data/, bin/ and obj/ out).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first, from the project files alone: this layer is reused until a dependency changes.
COPY .editorconfig ./
COPY backend/global.json backend/Directory.Build.props backend/Directory.Packages.props backend/
COPY backend/src/TonTuyau.Api/TonTuyau.Api.csproj backend/src/TonTuyau.Api/
COPY backend/src/TonTuyau.Application/TonTuyau.Application.csproj backend/src/TonTuyau.Application/
COPY backend/src/TonTuyau.Infrastructure/TonTuyau.Infrastructure.csproj backend/src/TonTuyau.Infrastructure/
COPY backend/src/TonTuyau.TubeArchivist/TonTuyau.TubeArchivist.csproj backend/src/TonTuyau.TubeArchivist/
COPY backend/src/TonTuyau.YouTube/TonTuyau.YouTube.csproj backend/src/TonTuyau.YouTube/
WORKDIR /src/backend
RUN dotnet restore src/TonTuyau.Api/TonTuyau.Api.csproj --runtime linux-x64
COPY backend/src/ src/
# linux-x64 only: just that platform's native libraries (SkiaSharp's libSkiaSharp.so), framework-dependent.
RUN dotnet publish src/TonTuyau.Api/TonTuyau.Api.csproj \
      --configuration Release --runtime linux-x64 --self-contained false --no-restore --output /app \
 && rm -f /app/appsettings.Development.json

# yt-dlp and Deno (1.5: TonTuyau reads YouTube with yt-dlp, which runs YouTube's JavaScript with Deno), and ffmpeg
# (2.0: yt-dlp merges a download's video and audio with it), pinned: each version with the SHA-256 its GitHub release
# publishes, checked before use. YouTube changes often and yt-dlp follows: a new yt-dlp is a new TonTuyau release.
# ffmpeg is a static build of a released FFmpeg (FFmpeg-Builds', formerly BtbN's; LGPL: TonTuyau only copies streams,
# never encodes), from a month-end build, kept about two years (the daily ones go after two weeks): the monthly rebuild
# finds it again.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS tools
ARG YTDLP_VERSION=2026.11.23
ARG YTDLP_SHA256=249ddb058234276bc449b9cd9492aad9f133bda5923c61a9e39983ae114ef17d
ARG DENO_VERSION=2.9.8
ARG DENO_SHA256=e890975bc2549807bbcc0b584ffafda72cc7c93349dd99c80483dd784f6c4609
ARG FFMPEG_BUILD=autobuild-2026-11-30-12-45
ARG FFMPEG_NAME=ffmpeg-n9.1-7-gb19b76de55-linux64-lgpl-9.1
ARG FFMPEG_SHA256=bf268ec74d429d326b1aabcce78012d463f383ada0a2d1c438f9343a753cb1d6
RUN apt-get update \
 && apt-get install --yes --no-install-recommends unzip xz-utils \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /tools
RUN curl --fail --silent --show-error --location --output yt-dlp \
      "https://github.com/yt-dlp/yt-dlp/releases/download/${YTDLP_VERSION}/yt-dlp_linux" \
 && echo "${YTDLP_SHA256}  yt-dlp" | sha256sum --check - \
 && curl --fail --silent --show-error --location --output deno.zip \
      "https://github.com/denoland/deno/releases/download/v${DENO_VERSION}/deno-x86_64-unknown-linux-gnu.zip" \
 && echo "${DENO_SHA256}  deno.zip" | sha256sum --check - \
 && unzip -q deno.zip deno \
 && rm deno.zip \
 && curl --fail --silent --show-error --location --output ffmpeg.tar.xz \
      "https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/download/${FFMPEG_BUILD}/${FFMPEG_NAME}.tar.xz" \
 && echo "${FFMPEG_SHA256}  ffmpeg.tar.xz" | sha256sum --check - \
 && tar --extract --xz --file ffmpeg.tar.xz --strip-components 2 \
      "${FFMPEG_NAME}/bin/ffmpeg" "${FFMPEG_NAME}/bin/ffprobe" \
 && rm ffmpeg.tar.xz

# The data folders, owned by the image's non-root user (app, uid 1654): made here, since the final image has no shell.
# Volumes mounted there start with this ownership. The media folder is mounted at /youtube (2.0: TonTuyau writes its
# downloads there, so the VM's folder must let the app user write).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS folders
RUN mkdir -p /out/data/art /out/data/tools /out/youtube

# Ubuntu "chiseled" (1.5.1): only what .NET needs (glibc, libstdc++, OpenSSL, ICU, time zones), no shell, no package
# manager, non-root. Deno needs nothing more (glibc, libgcc); yt-dlp also zlib (below); ffmpeg and ffprobe are static.
# CI runs each of them in the image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
ARG VERSION=dev
ARG REVISION=unknown
LABEL org.opencontainers.image.title="TonTuyau backend" \
      org.opencontainers.image.description="TonTuyau's API, import and downloads (a self-hosted, YouTube-like video library)" \
      org.opencontainers.image.source="https://github.com/TonTuyau/TonTuyau" \
      org.opencontainers.image.licenses="GPL-3.0-or-later" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"
COPY --from=folders --chown=1654:1654 /out/data /data
COPY --from=folders /out/youtube /youtube
COPY --from=build /app /app
COPY --from=tools --chmod=755 /tools/yt-dlp /tools/deno /tools/ffmpeg /tools/ffprobe /usr/local/bin/
# yt-dlp's packed Python opens zlib, which the chiseled image doesn't carry: the same Ubuntu 24.04 library, alone.
COPY --from=tools /usr/lib/x86_64-linux-gnu/libz.so.1 /usr/lib/x86_64-linux-gnu/libz.so.1
# `tontuyau` on the PATH: `docker exec tontuyau-backend tontuyau status`. Deno's cache in /tmp: the app user's home
# (/app) isn't writable.
ENV PATH="/app:${PATH}" \
    ASPNETCORE_HTTP_PORTS=8080 \
    TONTUYAU_MEDIA_ROOT=/youtube \
    TONTUYAU_ART_ROOT=/data/art \
    TONTUYAU_TOOLS_ROOT=/data/tools \
    DENO_DIR=/tmp/deno
USER 1654
WORKDIR /app
EXPOSE 8080
ENTRYPOINT ["/app/tontuyau"]
