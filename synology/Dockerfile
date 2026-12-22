# The Synology package (docs/synology.md): StroopwafelCast without Docker, for DSM 7.2 and later on x86-64. Docker is
# only where it is built. From the repository's root:
#   docker build -f synology/Dockerfile --build-arg VERSION=0.1.0 --build-arg BUILD=1 --output dist .

# ---- web and api: as in the image's Dockerfile, but with .NET in the package -----------------------------------------
FROM node:26.13.0-slim AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
ARG VERSION=0.1.0
ARG GIT_SHA=
WORKDIR /src
COPY Directory.Build.props StroopwafelCast.slnx ./
COPY src/StroopwafelCast.Core/StroopwafelCast.Core.csproj src/StroopwafelCast.Core/
COPY src/StroopwafelCast.Api/StroopwafelCast.Api.csproj src/StroopwafelCast.Api/
RUN dotnet restore src/StroopwafelCast.Api/StroopwafelCast.Api.csproj -r linux-x64
COPY src/ src/
RUN dotnet publish src/StroopwafelCast.Api/StroopwafelCast.Api.csproj -c Release -o /out -r linux-x64 --self-contained \
      -p:OpenApiGenerateDocuments=false -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false \
      -p:Version="${VERSION}" -p:SourceRevisionId="${GIT_SHA}" \
    && mkdir -p /out/third-party-programs/dotnet \
    && cp /usr/share/dotnet/LICENSE.txt /usr/share/dotnet/ThirdPartyNotices.txt /out/third-party-programs/dotnet/

# ---- package: Debian 12, because its glibc (2.36) is DSM 7.2's --------------------------------------------------------
FROM debian:bookworm AS package
ARG VERSION=0.1.0
ARG BUILD=1
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl
COPY scripts/get-ffmpeg.sh /tmp/get-ffmpeg.sh
RUN GET_FFMPEG_PLATFORM=deb GET_FFMPEG_DISTRO=bookworm bash /tmp/get-ffmpeg.sh /tmp/deb /tmp/notices/jellyfin-ffmpeg \
    && apt-get install -y --no-install-recommends /tmp/deb/*.deb libicu72 libssl3 && rm -r /tmp/deb
COPY --from=api /out /spk/target/app
COPY --from=web /web/dist /spk/target/app/wwwroot
COPY synology /src
COPY LICENSE /src/LICENSE
RUN mv /tmp/notices/jellyfin-ffmpeg /spk/target/app/third-party-programs/ && bash /src/pack.sh "$VERSION" "$BUILD" /out

FROM scratch
COPY --from=package /out/ /
