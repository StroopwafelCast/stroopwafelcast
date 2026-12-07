# StroopwafelCast: one container with the API, the web app, ffmpeg (jellyfin-ffmpeg) and the radio helpers (librtlsdr,
# welle-cli). Build: docker build -t stroopwafelcast --build-arg VERSION=0.1.0 --build-arg GIT_SHA=$(git rev-parse HEAD) .
# Run: see compose.yaml and docs/install.md.

# ---- web: the SPA, built from the committed API types (no .NET needed) -------------------------------------------
FROM node:26.13.0-slim AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

# ---- api: dotnet publish --------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
ARG VERSION=0.1.0
ARG GIT_SHA=
WORKDIR /src
COPY Directory.Build.props StroopwafelCast.slnx ./
COPY src/StroopwafelCast.Core/StroopwafelCast.Core.csproj src/StroopwafelCast.Core/
COPY src/StroopwafelCast.Api/StroopwafelCast.Api.csproj src/StroopwafelCast.Api/
RUN dotnet restore src/StroopwafelCast.Api/StroopwafelCast.Api.csproj -r linux-x64
COPY src/ src/
# Only linux-x64's native libraries (SkiaSharp, SQLite: every platform's would add ~500 MB). No OpenAPI document at
# build time (it's committed, and writes into ../../web), no git here (the commit comes in as GIT_SHA), no apphost
# (the image runs `dotnet StroopwafelCast.Api.dll`).
RUN dotnet publish src/StroopwafelCast.Api/StroopwafelCast.Api.csproj -c Release -o /out --no-restore -r linux-x64 --self-contained false -p:UseAppHost=false \
      -p:OpenApiGenerateDocuments=false -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false \
      -p:Version="${VERSION}" -p:SourceRevisionId="${GIT_SHA}"

# ---- tools: jellyfin-ffmpeg's .deb and welle-cli (from Ubuntu's welle.io, without the GUI's Qt) ----------------------
FROM ubuntu:26.04 AS tools
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl && rm -rf /var/lib/apt/lists/*
COPY scripts/get-ffmpeg.sh /tmp/get-ffmpeg.sh
# The .deb, not the portable build: it bundles the Intel and AMD drivers (VAAPI) and vainfo (docs/transcoding.md). With
# its notices, and every bundled library's license (the package has only FFmpeg's): /out/doc becomes /usr/share/doc,
# next to the apt packages' copyright files.
RUN GET_FFMPEG_PLATFORM=deb bash /tmp/get-ffmpeg.sh /out/ffmpeg-deb /out/doc/jellyfin-ffmpeg
RUN apt-get update && cd /tmp && apt-get download welle.io && dpkg -x welle.io_*.deb /tmp/welle \
    && install -D -m 755 /tmp/welle/usr/bin/welle-cli /out/welle/welle-cli \
    && install -D -m 644 /tmp/welle/usr/share/doc/welle.io/copyright /out/doc/welle.io/copyright \
    && rm -rf /var/lib/apt/lists/*

# ---- runtime ----------------------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0-resolute
ARG VERSION=0.1.0
# librtlsdr0: RTL-SDR sticks (P/Invoke). The rest: what welle-cli links against. tini: PID 1. curl: the healthcheck.
# jellyfin-ffmpeg's .deb (into /usr/lib/jellyfin-ffmpeg, with the Ubuntu libraries it needs), mounted so the package
# file itself stays out of the image.
RUN --mount=type=bind,from=tools,source=/out/ffmpeg-deb,target=/tmp/ffmpeg-deb \
    apt-get update && apt-get install -y --no-install-recommends \
      librtlsdr0 libairspy0 libfaad2 libsoapysdr0.8 libfftw3-single3 libmp3lame0 libmpg123-0t64 libasound2t64 \
      tini curl tzdata ca-certificates /tmp/ffmpeg-deb/*.deb \
    && rm -rf /var/lib/apt/lists/*
COPY --from=tools /out/welle /usr/lib/welle
COPY --from=tools /out/doc/ /usr/share/doc/
RUN if ldd /usr/lib/welle/welle-cli | grep "not found"; then echo "welle-cli misses libraries" >&2; exit 1; fi \
    && /usr/lib/jellyfin-ffmpeg/ffprobe -version | head -1 && /usr/lib/jellyfin-ffmpeg/vainfo --help > /dev/null
WORKDIR /app
COPY --from=api /out ./
COPY --from=web /web/dist ./wwwroot
COPY --chmod=755 docker/entrypoint.sh /usr/local/bin/entrypoint.sh

# The data folder is /config in a container (no variable here: it would override one set before the rename).
ENV ASPNETCORE_HTTP_PORTS=8097 \
    StroopwafelCast__FfmpegDir=/usr/lib/jellyfin-ffmpeg \
    StroopwafelCast__Radio__WelleCli=/usr/lib/welle/welle-cli \
    NVIDIA_DRIVER_CAPABILITIES=compute,video,utility \
    PUID=1000 \
    PGID=1000 \
    HOME=/tmp

VOLUME /config
EXPOSE 8097
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 \
  CMD curl -fsS "http://localhost:${ASPNETCORE_HTTP_PORTS:-8097}/api/health" > /dev/null || exit 1

LABEL org.opencontainers.image.title="StroopwafelCast" \
      org.opencontainers.image.description="A self-hosted media server for movies, TV and radio." \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.licenses="GPL-3.0-or-later"

ENTRYPOINT ["/usr/bin/tini", "--", "/usr/local/bin/entrypoint.sh"]
CMD ["dotnet", "/app/StroopwafelCast.Api.dll"]
