#!/usr/bin/env bash
# Downloads the portable jellyfin-ffmpeg build (ffmpeg + ffprobe, NVENC/NVDEC/VAAPI enabled) into
# .tools/ffmpeg for local development, or into the folder given (the Docker image: /usr/lib/jellyfin-ffmpeg).
# With a second folder (the Docker image's /usr/share/doc/jellyfin-ffmpeg) it also writes the notices that go with
# the binaries, which the tarball doesn't have: what the build is and where its source is (README), the GPL-3 text,
# FFmpeg's own copyright file, and the license of the FDK AAC library built into it. See docs/docker.md.
# No root needed. The version lives only here.
#   Usage: scripts/get-ffmpeg.sh [destination [notices]]
set -euo pipefail

VERSION="${JELLYFIN_FFMPEG_VERSION:-8.1.3-2}"
ASSET="jellyfin-ffmpeg_${VERSION}_portable_linux64-gpl.tar.xz"
URL="https://github.com/jellyfin/jellyfin-ffmpeg/releases/download/v${VERSION}/${ASSET}"
SOURCE="https://github.com/jellyfin/jellyfin-ffmpeg/tree/v${VERSION}"
RAW="https://raw.githubusercontent.com/jellyfin/jellyfin-ffmpeg/v${VERSION}"

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DEST="${1:-$ROOT/.tools/ffmpeg}"
NOTICES="${2:-}"

fetch() { curl -fsSL --retry 3 "$@"; }

write_notices() {
  mkdir -p "$NOTICES"
  fetch -o "$NOTICES/copyright" "$RAW/debian/copyright"
  fetch -o "$NOTICES/COPYING.GPLv3" "$RAW/COPYING.GPLv3"
  cat > "$NOTICES/README" <<EOF
jellyfin-ffmpeg ${VERSION}: ffmpeg and ffprobe in /usr/lib/jellyfin-ffmpeg are its portable Linux build, unchanged:
  ${URL}

As a whole they are licensed GPL-3.0-or-later (COPYING.GPLv3; \`ffmpeg -L\`). FFmpeg's own files and their
licenses are listed in copyright.

Source: ${SOURCE}
  FFmpeg with Jellyfin's changes (debian/patches), and builder/scripts.d: every library built into the binaries,
  with the repository and commit it was built from.
EOF

  # fdk-aac-stripped (the Fraunhofer FDK AAC library with everything but AAC-LC taken out) asks for its license text
  # to go with the binary and its source to be offered. The commit is the one jellyfin-ffmpeg's builder pins.
  if "$DEST/ffmpeg" -hide_banner -version | grep -q -- "--enable-libfdk-aac"; then
    local script repo commit
    script="$(fetch "$RAW/builder/scripts.d/50-fdk-aac-stripped.sh")"
    repo="$(sed -n 's/^SCRIPT_REPO="\(.*\)\.git"$/\1/p' <<< "$script")"
    commit="$(sed -n 's/^SCRIPT_COMMIT="\(.*\)"$/\1/p' <<< "$script")"
    if [[ -z "$repo" || -z "$commit" ]]; then
      echo "Can't tell which fdk-aac jellyfin-ffmpeg $VERSION is built with" >&2
      exit 1
    fi
    fetch -o "$NOTICES/fdk-aac-stripped.NOTICE" "$repo/-/raw/$commit/NOTICE"
    cat >> "$NOTICES/README" <<EOF

Built in: fdk-aac-stripped, the Fraunhofer FDK AAC library with everything but AAC-LC taken out, under the license
in fdk-aac-stripped.NOTICE. Its source: ${repo}/-/tree/${commit}
EOF
  fi
  echo "Notices written to $NOTICES"
}

if [[ -x "$DEST/ffprobe" ]] && "$DEST/ffprobe" -version 2>/dev/null | grep -q "${VERSION%%-*}"; then
  echo "jellyfin-ffmpeg $VERSION already installed in $DEST"
  if [[ -n "$NOTICES" ]]; then write_notices; fi
  exit 0
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

echo "Downloading $URL"
curl -fL --retry 3 -o "$TMP/$ASSET" "$URL"
mkdir -p "$TMP/x"
tar -xJf "$TMP/$ASSET" -C "$TMP/x"

rm -rf "$DEST"
mkdir -p "$DEST"
# The tarball contains ffmpeg and ffprobe at its root (older releases nest them in a folder).
find "$TMP/x" -maxdepth 2 -type f \( -name ffmpeg -o -name ffprobe \) -exec cp {} "$DEST/" \;
chmod +x "$DEST/ffmpeg" "$DEST/ffprobe"
"$DEST/ffprobe" -version | head -1
echo "Installed to $DEST"
if [[ -n "$NOTICES" ]]; then write_notices; fi
