#!/usr/bin/env bash
# Downloads the portable jellyfin-ffmpeg build (ffmpeg + ffprobe, NVENC/NVDEC/VAAPI enabled) into
# .tools/ffmpeg for local development, or into the folder given.
# With a second folder (the Docker image's /usr/share/doc/jellyfin-ffmpeg) it also writes the notices that go with
# the binaries, which the downloads don't have: what the build is and where its source is (README), the GPL-3 text,
# FFmpeg's own copyright file, and the licenses of what's built in or bundled. See docs/docker.md.
# GET_FFMPEG_PLATFORM=win64 takes the portable Windows build instead (ffmpeg.exe, ffprobe.exe) for the Windows package,
# run in Git Bash on the Windows runner (docs/windows.md).
# GET_FFMPEG_PLATFORM=deb only downloads jellyfin-ffmpeg's .deb for the image's Ubuntu (GET_FFMPEG_DISTRO, resolute)
# into the destination, for the Dockerfile to install: unlike the portable build it carries the Intel and AMD GPU
# drivers (VAAPI) and vainfo. Its notices add the license file of every library and driver bundled in it.
# GET_FFMPEG_ARCH=arm64 takes the .deb for arm64 (amd64 by default). It can differ from this machine's: nothing in the
# package is run here.
# No root needed. The version lives only here.
#   Usage: [GET_FFMPEG_PLATFORM=win64|deb] [GET_FFMPEG_ARCH=arm64] scripts/get-ffmpeg.sh [destination [notices]]
set -euo pipefail

VERSION="${JELLYFIN_FFMPEG_VERSION:-8.1.3-2}"
PLATFORM="${GET_FFMPEG_PLATFORM:-linux64}"
ARCH="${GET_FFMPEG_ARCH:-amd64}"
case "$ARCH:$PLATFORM" in
  amd64:* | arm64:deb) ;;
  *)
    echo "GET_FFMPEG_ARCH is amd64, or arm64 with GET_FFMPEG_PLATFORM=deb, not $ARCH with $PLATFORM" >&2
    exit 1
    ;;
esac
case "$PLATFORM" in
  linux64)
    ASSET="jellyfin-ffmpeg_${VERSION}_portable_linux64-gpl.tar.xz"
    EXE=""
    BUILT="ffmpeg and ffprobe in /usr/lib/jellyfin-ffmpeg are its portable Linux build"
    ;;
  win64)
    ASSET="jellyfin-ffmpeg_${VERSION}_portable_win64-clang-gpl.zip"
    EXE=".exe"
    BUILT="ffmpeg.exe and ffprobe.exe in StroopwafelCast's ffmpeg folder are its portable Windows build"
    ;;
  deb)
    DISTRO="${GET_FFMPEG_DISTRO:-resolute}"
    ASSET="jellyfin-ffmpeg${VERSION%%.*}_${VERSION}-${DISTRO}_${ARCH}.deb"
    EXE=""
    BUILT="ffmpeg, ffprobe and vainfo in /usr/lib/jellyfin-ffmpeg, with the libraries and GPU drivers in its lib folder, are its .deb for Ubuntu (${DISTRO}, ${ARCH})"
    ;;
  *)
    echo "GET_FFMPEG_PLATFORM is linux64, win64 or deb, not $PLATFORM" >&2
    exit 1
    ;;
esac
URL="https://github.com/jellyfin/jellyfin-ffmpeg/releases/download/v${VERSION}/${ASSET}"
SOURCE="https://github.com/jellyfin/jellyfin-ffmpeg/tree/v${VERSION}"
RAW="https://raw.githubusercontent.com/jellyfin/jellyfin-ffmpeg/v${VERSION}"

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DEST="${1:-$ROOT/.tools/ffmpeg}"
NOTICES="${2:-}"

fetch() { curl -fsSL --retry 3 "$@"; }

# Where a library keeps its license, first match wins (fdk-aac's is its NOTICE; Mesa's is docs/license.rst).
LICENSE_FILES=(LICENSE LICENSE.md LICENSE.txt LICENSE.TXT LICENCE COPYING COPYING.LIB COPYING.LGPL COPYING.txt
  License.txt docs/license.rst Copyright COPYRIGHT LICENSES/Apache-2.0 NOTICE)
# A second license next to the first.
declare -A SECOND_LICENSE=([rkmpp]=LICENSES/MIT)
# Libraries with no license file, only the license at the top of their sources (MIT): that comment from one file.
declare -A LICENSE_IN_SOURCE=([libdrm]=xf86drm.c [nv-codec-headers]=include/ffnvcodec/nvEncodeAPI.h)

# The .deb's docker-build.sh builds what the package bundles, each pinned (`git clone -b <ref> <repo>`, or a
# `<name>_link=` archive). Every one's license file is fetched at that ref into the notices as bundled-<name>-<file>
# (plus its NOTICE, which Apache-2.0 asks to go along), and listed in the README. One without a license fails.
# What only the other processor's package bundles (Intel's drivers, Rockchip's libraries) is left out.
write_bundled_notices() {
  local script line key ref url kind name dir base found file member other listing="" missing=""
  local assign_re='^[[:space:]]*([a-z0-9_]+)="([^"]*)"[[:space:]]*$'
  local clone_re='git clone(.*) (https://[^[:space:]]+)([[:space:]]+([a-z0-9_-]+))?'
  local branch_re='-b ([^[:space:]]+)'
  local gitlab_archive_re='^(https://[^/]+/.+)/-/archive/([^/]+)/'
  local github_release_re='^https://github\.com/([^/]+/[^/]+)/releases/download/([^/]+)/'
  local -A vars=()
  local sources=()
  script="$(fetch "$RAW/docker-build.sh")"
  other=prepare_extra_arm
  if [[ "$ARCH" == arm64 ]]; then other=prepare_extra_amd64; fi
  if ! grep -q "^$other() {" <<< "$script"; then
    echo "docker-build.sh has no $other: can't tell what $ASSET bundles" >&2
    exit 1
  fi
  script="$(sed "/^$other() {/,/^}/d" <<< "$script")"

  expand() {
    local text="$1" k pattern
    for k in "${!vars[@]}"; do
      pattern='${'"$k"'}'
      text="${text//"$pattern"/"${vars[$k]}"}"
    done
    printf '%s' "$text"
  }

  while IFS= read -r line; do
    if [[ "$line" =~ $assign_re ]]; then
      key="${BASH_REMATCH[1]}"
      vars[$key]="$(expand "${BASH_REMATCH[2]}")"
      if [[ "$key" == *_link ]]; then sources+=("archive ${vars[$key]} - -"); fi
    elif [[ "$line" =~ $clone_re ]]; then
      url="${BASH_REMATCH[2]}"
      dir="${BASH_REMATCH[4]:--}"
      ref=HEAD
      if [[ "${BASH_REMATCH[1]}" =~ $branch_re ]]; then ref="$(expand "${BASH_REMATCH[1]}")"; fi
      sources+=("git ${url%.git} $ref $dir")
    fi
  done <<< "$script"

  local tmp
  tmp="$(mktemp -d)"
  # get <file>: the file from this source into $tmp/l (non-empty), or fails.
  get() {
    # A failed download leaves the last file in place: never take that for this one.
    rm -f "$tmp/l"
    case "$kind" in
      raw) fetch -o "$tmp/l" "$base/$1" 2> /dev/null ;;
      googlesource) fetch "$base/+/refs/tags/$ref/$1?format=TEXT" 2> /dev/null | base64 -d > "$tmp/l" 2> /dev/null ;;
      tar)
        # A listing first: grep stopping early would fail tar (pipefail).
        [[ -s "$tmp/list" ]] || tar -tf "$tmp/src" > "$tmp/list" 2> /dev/null
        member="$(grep -x -m1 "[^/]*/$1" "$tmp/list")" || return 1
        tar -xOf "$tmp/src" "$member" > "$tmp/l" 2> /dev/null
        ;;
    esac
    [[ -s "$tmp/l" ]]
  }

  local entry
  for entry in "${sources[@]}"; do
    read -r kind url ref dir <<< "$entry"
    if [[ "$kind" == archive ]]; then
      if [[ "$url" =~ $gitlab_archive_re ]]; then
        url="${BASH_REMATCH[1]}"; ref="${BASH_REMATCH[2]}"; kind=raw; base="$url/-/raw/$ref"
      elif [[ "$url" =~ $github_release_re ]]; then
        ref="${BASH_REMATCH[2]}"; kind=raw; base="https://raw.githubusercontent.com/${BASH_REMATCH[1]}/$ref"
        url="https://github.com/${BASH_REMATCH[1]}"
      else
        # A plain tarball (GNU, fftw.org): the license from its top folder.
        kind=tar; ref="$(basename "$url")"
        fetch -o "$tmp/src" "$url"
      fi
    elif [[ "$url" =~ ^https://github\.com/(.+)$ ]]; then
      kind=raw; base="https://raw.githubusercontent.com/${BASH_REMATCH[1]}/$ref"
    elif [[ "$url" == *googlesource.com* ]]; then
      kind=googlesource; base="$url"
    else
      kind=raw; base="$url/-/raw/$ref"
    fi
    name="$(basename "$url")"
    name="${name%%.tar*}"
    name="${name%%-[0-9]*}"
    # Cloned into a folder of its own name: one repository holds more than one library.
    if [[ "$dir" != - ]]; then name="$dir"; fi

    found=""
    for file in "${LICENSE_FILES[@]}"; do
      if get "$file"; then
        mv "$tmp/l" "$NOTICES/bundled-$name-${file##*/}"
        found="$file"
        break
      fi
    done
    # A NOTICE of a few bytes only points at the license ("LICENSE"): nothing to add.
    if [[ -n "$found" && "$found" != NOTICE ]] && get NOTICE && (($(wc -c < "$tmp/l") > 64)); then
      mv "$tmp/l" "$NOTICES/bundled-$name-NOTICE"
    fi
    file="${SECOND_LICENSE[$name]:-}"
    if [[ -n "$file" ]]; then
      if get "$file"; then mv "$tmp/l" "$NOTICES/bundled-$name-${file##*/}"; else found=""; fi
    fi
    file="${LICENSE_IN_SOURCE[$name]:-}"
    if [[ -z "$found" && -n "$file" ]] && get "$file"; then
      # The first comment block that holds the license (an author block may come before it).
      awk '/\/\*/ { block = "" ; inside = 1 } inside { block = block $0 "\n" }
        /\*\// && inside { inside = 0; if (block ~ /Permission is hereby granted/) { printf "%s", block; exit } }' \
        "$tmp/l" > "$NOTICES/bundled-$name-${file##*/}.license"
      [[ -s "$NOTICES/bundled-$name-${file##*/}.license" ]] && found="$file"
    fi
    rm -f "$tmp/src" "$tmp/list"
    if [[ -z "$found" ]]; then
      missing="$missing $name@$ref"
      continue
    fi
    listing+="  $name $ref: $url"$'\n'
  done
  rm -rf "$tmp"
  if [[ -n "$missing" ]]; then
    echo "No license file found for these libraries bundled in $ASSET:$missing" >&2
    exit 1
  fi
  {
    echo
    echo "Bundled in the package (its lib folder), each with its license here as bundled-<name>-<file>:"
    printf '%s' "$listing"
  } >> "$NOTICES/README"
}

write_notices() {
  mkdir -p "$NOTICES"
  fetch -o "$NOTICES/copyright" "$RAW/debian/copyright"
  fetch -o "$NOTICES/COPYING.GPLv3" "$RAW/COPYING.GPLv3"
  local built_from="builder/scripts.d: every library built into the binaries,
  with the repository and commit it was built from."
  if [[ "$PLATFORM" == deb ]]; then
    built_from="docker-build.sh: every library and driver bundled in the package,
  with the repository and version it was built from."
  fi
  cat > "$NOTICES/README" << EOF
jellyfin-ffmpeg ${VERSION}: ${BUILT}, unchanged:
  ${URL}

As a whole they are licensed GPL-3.0-or-later (COPYING.GPLv3; \`ffmpeg -L\`). FFmpeg's own files and their
licenses are listed in copyright.

Source: ${SOURCE}
  FFmpeg with Jellyfin's changes (debian/patches), and ${built_from}
EOF

  if [[ "$PLATFORM" == deb ]]; then
    # fdk-aac-stripped comes along with the rest (its archive is pinned in docker-build.sh too).
    write_bundled_notices
  # fdk-aac-stripped (the Fraunhofer FDK AAC library with everything but AAC-LC taken out) asks for its license text
  # to go with the binary and its source to be offered. The commit is the one jellyfin-ffmpeg's builder pins.
  elif "$DEST/ffmpeg$EXE" -hide_banner -version | grep -q -- "--enable-libfdk-aac"; then
    local script repo commit
    script="$(fetch "$RAW/builder/scripts.d/50-fdk-aac-stripped.sh")"
    repo="$(sed -n 's/^SCRIPT_REPO="\(.*\)\.git"$/\1/p' <<< "$script")"
    commit="$(sed -n 's/^SCRIPT_COMMIT="\(.*\)"$/\1/p' <<< "$script")"
    if [[ -z "$repo" || -z "$commit" ]]; then
      echo "Can't tell which fdk-aac jellyfin-ffmpeg $VERSION is built with" >&2
      exit 1
    fi
    fetch -o "$NOTICES/fdk-aac-stripped.NOTICE" "$repo/-/raw/$commit/NOTICE"
    cat >> "$NOTICES/README" << EOF

Built in: fdk-aac-stripped, the Fraunhofer FDK AAC library with everything but AAC-LC taken out, under the license
in fdk-aac-stripped.NOTICE. Its source: ${repo}/-/tree/${commit}
EOF
  fi
  echo "Notices written to $NOTICES"
}

if [[ "$PLATFORM" == deb ]]; then
  mkdir -p "$DEST"
  if [[ -s "$DEST/$ASSET" ]]; then
    echo "$ASSET already in $DEST"
  else
    echo "Downloading $URL"
    curl -fL --retry 3 -o "$DEST/$ASSET.part" "$URL"
    mv "$DEST/$ASSET.part" "$DEST/$ASSET"
  fi
  if [[ -n "$NOTICES" ]]; then write_notices; fi
  exit 0
fi

if [[ -x "$DEST/ffprobe$EXE" ]] && "$DEST/ffprobe$EXE" -version 2>/dev/null | grep -q "${VERSION%%-*}"; then
  echo "jellyfin-ffmpeg $VERSION already installed in $DEST"
  if [[ -n "$NOTICES" ]]; then write_notices; fi
  exit 0
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

echo "Downloading $URL"
curl -fL --retry 3 -o "$TMP/$ASSET" "$URL"
mkdir -p "$TMP/x"
if [[ "$ASSET" == *.zip ]]; then
  # Git Bash may lack unzip; the Windows runner has 7-Zip.
  if command -v unzip > /dev/null; then unzip -q "$TMP/$ASSET" -d "$TMP/x"; else 7z x -bd -o"$TMP/x" "$TMP/$ASSET" > /dev/null; fi
else
  tar -xJf "$TMP/$ASSET" -C "$TMP/x"
fi

rm -rf "$DEST"
mkdir -p "$DEST"
# The archive contains ffmpeg and ffprobe at its root (older releases nest them in a folder).
find "$TMP/x" -maxdepth 2 -type f \( -name "ffmpeg$EXE" -o -name "ffprobe$EXE" \) -exec cp {} "$DEST/" \;
chmod +x "$DEST/ffmpeg$EXE" "$DEST/ffprobe$EXE"
"$DEST/ffprobe$EXE" -version | head -1
echo "Installed to $DEST"
if [[ -n "$NOTICES" ]]; then write_notices; fi
