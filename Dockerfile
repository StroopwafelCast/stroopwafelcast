# StroopwafelCast: one container with the API, the web app, ffmpeg (jellyfin-ffmpeg) and the radio libraries (librtlsdr,
# libfaad2). Build: docker build -t stroopwafelcast --build-arg VERSION=0.1.0 --build-arg GIT_SHA=$(git rev-parse HEAD) .
# Run: see compose.yaml and docs/install.md.
# For x86-64 and arm64. The stages before the runtime run on the building computer's own processor, whatever the image
# is for: they only make or download files.

# ---- web: the SPA, built from the committed API types (no .NET needed) -------------------------------------------
FROM --platform=$BUILDPLATFORM node:26.13.0-slim AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

# ---- api: dotnet publish --------------------------------------------------------------------------------------------
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS api
ARG TARGETARCH
WORKDIR /src
COPY Directory.Build.props StroopwafelCast.slnx ./
COPY src/StroopwafelCast.Core/StroopwafelCast.Core.csproj src/StroopwafelCast.Core/
COPY src/StroopwafelCast.Api/StroopwafelCast.Api.csproj src/StroopwafelCast.Api/
RUN dotnet restore src/StroopwafelCast.Api/StroopwafelCast.Api.csproj -a $TARGETARCH
COPY src/ src/
ARG VERSION=0.1.0
ARG GIT_SHA=
# Only this processor's native libraries (SkiaSharp, SQLite: every platform's would add ~500 MB). No OpenAPI document at
# build time (it's committed, and writes into ../../web), no git here (the commit comes in as GIT_SHA), no apphost
# (the image runs `dotnet StroopwafelCast.Api.dll`).
RUN dotnet publish src/StroopwafelCast.Api/StroopwafelCast.Api.csproj -c Release -o /out --no-restore -a $TARGETARCH --self-contained false -p:UseAppHost=false \
      -p:OpenApiGenerateDocuments=false -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false \
      -p:Version="${VERSION}" -p:SourceRevisionId="${GIT_SHA}"

# ---- tools: jellyfin-ffmpeg's .deb ----------------------------------------------------------------------------------
FROM --platform=$BUILDPLATFORM ubuntu:26.04 AS tools
ARG TARGETARCH
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl && rm -rf /var/lib/apt/lists/*
COPY scripts/get-ffmpeg.sh /tmp/get-ffmpeg.sh
# The .deb, not the portable build: it bundles the Intel and AMD drivers (VAAPI) and vainfo (docs/transcoding.md). With
# its notices, and every bundled library's license (the package has only FFmpeg's): /out/doc becomes /usr/share/doc,
# next to the apt packages' copyright files.
RUN GET_FFMPEG_PLATFORM=deb GET_FFMPEG_ARCH=$TARGETARCH bash /tmp/get-ffmpeg.sh /out/ffmpeg-deb /out/doc/jellyfin-ffmpeg

# ---- runtime ----------------------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0-resolute
ARG VERSION=0.1.0
# The upgrade gets Ubuntu's security fixes that the base image does not have yet.
# librtlsdr0: RTL-SDR sticks, libfaad2: DAB+ sound (both P/Invoke). tini: PID 1. curl: the healthcheck.
# jellyfin-ffmpeg's .deb (into /usr/lib/jellyfin-ffmpeg, with the Ubuntu libraries it needs), mounted so the package
# file itself stays out of the image.
RUN --mount=type=bind,from=tools,source=/out/ffmpeg-deb,target=/tmp/ffmpeg-deb \
    apt-get update && apt-get upgrade -y --no-install-recommends \
    && apt-get install -y --no-install-recommends \
      librtlsdr0 libfaad2 \
      tini curl tzdata ca-certificates /tmp/ffmpeg-deb/*.deb \
    && rm -rf /var/lib/apt/lists/*
COPY --from=tools /out/doc/ /usr/share/doc/
RUN /usr/lib/jellyfin-ffmpeg/ffprobe -version | head -1 && /usr/lib/jellyfin-ffmpeg/vainfo --help > /dev/null
WORKDIR /app
COPY --from=api /out ./
COPY --from=web /web/dist ./wwwroot
COPY --chmod=755 docker/entrypoint.sh /usr/local/bin/entrypoint.sh

# The data folder is /config in a container (no variable here: it would override one set before the rename).
ENV ASPNETCORE_HTTP_PORTS=8097 \
    StroopwafelCast__FfmpegDir=/usr/lib/jellyfin-ffmpeg \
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
