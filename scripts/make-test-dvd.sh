#!/usr/bin/env bash
# A tiny real DVD-Video for tests and the e2e (M14): dvdauthor + spumux + genisoimage, clips from ffmpeg.
#   scripts/make-test-dvd.sh <out-dir>   →  <out-dir>/Test Disc.iso and <out-dir>/VIDEO_TS/
# First play runs a 2 s intro title, whose end calls the root menu: a still with 3 s of music and five buttons
# (Play the film, Resume, Chapters, the Extra, German sound + play). The chapters menu is a 2 s motion menu with three
# buttons that loops (its post command plays it again). The film (title 2) is 12 s with chapters at 0, 4 and 8 s, two
# sound tracks (English 440 Hz, German 660 Hz) and two subtitle streams (English: boxes at 1-3 s and 5-7 s; Dutch: one
# at 2-4 s and a forced one at 9-11 s); the extra (title 3) 3 s. Every title's end calls the root menu. Needs ffmpeg
# (.tools/ffmpeg or the PATH), dvdauthor (with spumux) and genisoimage.
set -euo pipefail
OUT=${1:?usage: make-test-dvd.sh <out-dir>}
ROOT=$(cd "$(dirname "$0")/.." && pwd)
FF=$ROOT/.tools/ffmpeg/ffmpeg
[ -x "$FF" ] || FF=$(command -v ffmpeg)
for tool in dvdauthor spumux genisoimage; do
  command -v "$tool" >/dev/null || { echo "make-test-dvd: $tool is missing (apt install dvdauthor genisoimage)" >&2; exit 2; }
done
mkdir -p "$OUT"
W=$(mktemp -d)
[ -n "${KEEP:-}" ] || trap 'rm -rf "$W"' EXIT

# PAL DVD MPEG-2 at a low bitrate (the disc stays small), 16:9.
dvd() { # <inputs and maps…> <out.mpg>
  local out=${*: -1}
  "$FF" -nostdin -v error -y "${@:1:$#-1}" -target pal-dvd -aspect 16:9 -b:v 1500k -maxrate 3000k "$out"
}
dvd -f lavfi -i "testsrc2=size=720x576:rate=25:duration=2" -f lavfi -i "sine=frequency=220:duration=2" \
  -map 0:v -map 1:a "$W/intro.mpg"
dvd -f lavfi -i "testsrc2=size=720x576:rate=25:duration=12" -f lavfi -i "sine=frequency=440:duration=12" \
  -f lavfi -i "sine=frequency=660:duration=12" -map 0:v -map 1:a -map 2:a "$W/film.mpg"
dvd -f lavfi -i "testsrc=size=720x576:rate=25:duration=3" -f lavfi -i "sine=frequency=550:duration=3" \
  -map 0:v -map 1:a "$W/extra.mpg"
# The root menu: half a second of picture (a still) with three seconds of music; the chapters menu: a 2 s clip.
dvd -f lavfi -i "color=c=0x203060:size=720x576:rate=25:duration=0.48" -f lavfi -i "sine=frequency=330:duration=3" \
  -map 0:v -map 1:a "$W/root-bg.mpg"
dvd -f lavfi -i "testsrc2=size=720x576:rate=25:duration=2" -f lavfi -i "sine=frequency=880:duration=2" \
  -map 0:v -map 1:a "$W/chapters-bg.mpg"

# Button overlays: grey boxes in the picture (they become the overlay's bitmap: spumux drops see-through pixels), yellow
# when highlighted, red when pressed.
boxes() { # <out.png> <colour> <x y w h>…
  local out=$1 colour=$2
  shift 2
  local draw="format=rgba"
  while [ $# -ge 4 ]; do draw="$draw,drawbox=x=$1:y=$2:w=$3:h=$4:color=$colour:t=6:replace=1"; shift 4; done
  "$FF" -nostdin -v error -y -f lavfi -i "color=c=black@0.0:size=720x576,format=rgba" -vf "$draw" -frames:v 1 "$out"
}
ROOT_BOXES=(60 420 100 80 180 420 100 80 300 420 100 80 420 420 100 80 540 420 100 80)
CHAPTER_BOXES=(100 200 160 120 300 200 160 120 500 200 160 120)
boxes "$W/root-normal.png" "gray" "${ROOT_BOXES[@]}"
boxes "$W/root-highlight.png" "yellow" "${ROOT_BOXES[@]}"
boxes "$W/root-select.png" "red" "${ROOT_BOXES[@]}"
boxes "$W/chapters-normal.png" "gray" "${CHAPTER_BOXES[@]}"
boxes "$W/chapters-highlight.png" "yellow" "${CHAPTER_BOXES[@]}"
boxes "$W/chapters-select.png" "red" "${CHAPTER_BOXES[@]}"

cat > "$W/root.xml" <<EOF
<subpictures format="PAL"><stream><spu force="yes" start="00:00:00.00" image="$W/root-normal.png"
  highlight="$W/root-highlight.png" select="$W/root-select.png">
  <button name="play" x0="60" y0="420" x1="160" y1="500" left="german" right="resume"/>
  <button name="resume" x0="180" y0="420" x1="280" y1="500" left="play" right="chapters"/>
  <button name="chapters" x0="300" y0="420" x1="400" y1="500" left="resume" right="extra"/>
  <button name="extra" x0="420" y0="420" x1="520" y1="500" left="chapters" right="german"/>
  <button name="german" x0="540" y0="420" x1="640" y1="500" left="extra" right="play"/>
</spu></stream></subpictures>
EOF
cat > "$W/chapters.xml" <<EOF
<subpictures format="PAL"><stream><spu force="yes" start="00:00:00.00" image="$W/chapters-normal.png"
  highlight="$W/chapters-highlight.png" select="$W/chapters-select.png">
  <button name="c1" x0="100" y0="200" x1="260" y1="320" left="back" right="c2"/>
  <button name="c2" x0="300" y0="200" x1="460" y1="320" left="c1" right="back"/>
  <button name="back" x0="500" y0="200" x1="660" y1="320" left="c2" right="c1"/>
</spu></stream></subpictures>
EOF
spumux -m dvd -s 0 "$W/root.xml" < "$W/root-bg.mpg" > "$W/root.mpg" 2>"$W/spumux.log"
spumux -m dvd -s 0 "$W/chapters.xml" < "$W/chapters-bg.mpg" > "$W/chapters.mpg" 2>>"$W/spumux.log"

# The film's subtitles: filled boxes low in the picture (white for English, cyan for Dutch).
line() { # <out.png> <colour> <y>
  "$FF" -nostdin -v error -y -f lavfi -i "color=c=black@0.0:size=720x576,format=rgba" \
    -vf "drawbox=x=200:y=$3:w=320:h=40:color=$2:t=fill:replace=1" -frames:v 1 "$1"
}
line "$W/en1.png" white 460
line "$W/en2.png" white 500
line "$W/nl1.png" cyan 460
line "$W/nl2.png" cyan 500
cat > "$W/en.xml" <<EOF
<subpictures format="PAL"><stream>
  <spu start="00:00:01.00" end="00:00:03.00" image="$W/en1.png"/>
  <spu start="00:00:05.00" end="00:00:07.00" image="$W/en2.png"/>
</stream></subpictures>
EOF
cat > "$W/nl.xml" <<EOF
<subpictures format="PAL"><stream>
  <spu start="00:00:02.00" end="00:00:04.00" image="$W/nl1.png"/>
  <spu start="00:00:09.00" end="00:00:11.00" image="$W/nl2.png" force="yes"/>
</stream></subpictures>
EOF
spumux -m dvd -s 0 "$W/en.xml" < "$W/film.mpg" > "$W/film-en.mpg" 2>>"$W/spumux.log"
spumux -m dvd -s 1 "$W/nl.xml" < "$W/film-en.mpg" > "$W/film-subs.mpg" 2>>"$W/spumux.log"

cat > "$W/dvd.xml" <<EOF
<dvdauthor dest="$W/disc" jumppad="yes">
  <vmgm>
    <fpc>jump titleset 1 title 1;</fpc>
  </vmgm>
  <titleset>
    <menus>
      <video format="pal" aspect="16:9" widescreen="nopanscan"/>
      <audio lang="en"/>
      <subpicture><stream id="0" mode="widescreen"/></subpicture>
      <pgc entry="root">
        <button name="play">jump title 2;</button>
        <button name="resume">resume;</button>
        <button name="chapters">jump menu 2;</button>
        <button name="extra">jump title 3;</button>
        <button name="german">audio=1; jump title 2;</button>
        <vob file="$W/root.mpg" pause="inf"/>
      </pgc>
      <pgc>
        <button name="c1">jump title 2 chapter 1;</button>
        <button name="c2">jump title 2 chapter 2;</button>
        <button name="back">jump menu 1;</button>
        <vob file="$W/chapters.mpg"/>
        <post>jump menu 2;</post>
      </pgc>
    </menus>
    <titles>
      <video format="pal" aspect="16:9"/>
      <audio lang="en"/>
      <audio lang="de"/>
      <subpicture lang="en"><stream id="0" mode="widescreen"/></subpicture>
      <subpicture lang="nl"><stream id="1" mode="widescreen"/></subpicture>
      <pgc>
        <vob file="$W/intro.mpg"/>
        <post>call menu;</post>
      </pgc>
      <pgc>
        <vob file="$W/film-subs.mpg" chapters="0,0:04,0:08"/>
        <post>call menu;</post>
      </pgc>
      <pgc>
        <vob file="$W/extra.mpg"/>
        <post>call menu;</post>
      </pgc>
    </titles>
  </titleset>
</dvdauthor>
EOF
VIDEO_FORMAT=PAL dvdauthor -x "$W/dvd.xml" >"$W/dvdauthor.log" 2>&1 || { cat "$W/dvdauthor.log" >&2; exit 1; }

rm -rf "$OUT/VIDEO_TS" "$OUT/Test Disc.iso"
cp -r "$W/disc/VIDEO_TS" "$OUT/VIDEO_TS"
genisoimage -quiet -dvd-video -V TEST_DISC -o "$OUT/Test Disc.iso" "$W/disc"
