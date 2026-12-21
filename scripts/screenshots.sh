#!/usr/bin/env bash
# Screenshots for the website (stroopwafelcast.org, its src/assets/screenshots) from a demo library, so nothing of
# anyone's own shows: Blender's open films (CC BY) and public-domain films and shows as stand-in files of their length,
# Tears of Steel itself (CC BY, from download.blender.org) for the player, a public-domain Bonanza episode (from the
# Internet Archive) for Skip intro and Up next, silent stand-ins for CC-licensed albums, and made-up TV channels and
# radio stations. One channel is live, with NASA's launch of Artemis I (NASA asks for a credit, and for no NASA logo in
# promotion), and the stations come from a simulated RTL-SDR. Posters, artist pictures and covers come from the real TMDB
# (the image's built-in key), MusicBrainz, Wikipedia, Deezer and the Cover Art Archive, so run it by hand, never in CI.
# It runs the released image (as people see it), with a fresh data dir on port 5185; no real TV or radio stick is touched.
#   Usage: scripts/screenshots.sh [out-dir]   (default: ../stroopwafelcast.org/src/assets/screenshots)
#   SHOTS_IMAGE=stroopwafelcast:dev scripts/screenshots.sh: another image.
#   SHOTS_WEB=1: this repo's web app (built into web/dist) over the image's, for a UI change that isn't released yet.
#   SHOTS_KEEP=1: leave the server running afterwards (http://localhost:5185, sign in as alex / demo-password).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export PATH="$HOME/.nvm/versions/node/v26.13.0/bin:$PATH"
OUT="$(realpath -m "${1:-$ROOT/../stroopwafelcast.org/src/assets/screenshots}")"
IMAGE="${SHOTS_IMAGE:-ghcr.io/stroopwafelcast/stroopwafelcast:latest}"
CACHE="$ROOT/.tools/demo-media"
WORK="$(mktemp -d)"
FF="$ROOT/.tools/ffmpeg/ffmpeg"
[ -x "$FF" ] || { echo "No ffmpeg in .tools: npm run get-ffmpeg" >&2; exit 1; }
mkdir -p "$OUT" "$CACHE/stand-ins"
cleanup() {
  kill "${LIVE_PID:-}" 2>/dev/null || true
  [ -n "${SHOTS_KEEP:-}" ] || docker rm -fv stroopwafelcast-shots >/dev/null 2>&1 || true
  kill "${FILES_PID:-}" 2>/dev/null || true
  [ -n "${SHOTS_KEEP:-}" ] || rm -rf "$WORK"
}
trap cleanup EXIT

# ---- Films ----------------------------------------------------------------------------------------------------------
# A stand-in: black at 1 fps with silence, as long as the film (cached per length).
standin() { # standin <minutes> <output>
  local cached="$CACHE/stand-ins/$1.mp4"
  if [ ! -f "$cached" ]; then
    "$FF" -nostdin -v error -y -f lavfi -i "color=black:size=1280x720:rate=1" -f lavfi -i "anullsrc=r=48000:cl=stereo" \
      -t $(( $1 * 60 )) -c:v libx264 -preset ultrafast -crf 51 -g 600 -pix_fmt yuv420p -c:a aac -b:a 32k "$cached"
  fi
  mkdir -p "$(dirname "$2")"
  ln -s "$cached" "$2"
}
M="$WORK/media"
while IFS='|' read -r title minutes; do
  standin "$minutes" "$M/Films/$title/$title.mp4"
done <<'EOF'
Big Buck Bunny (2008)|10
Elephants Dream (2006)|11
Sintel (2010)|15
Cosmos Laundromat (2015)|12
Spring (2019)|8
Agent 327: Operation Barbershop (2017)|4
Sprite Fright (2021)|10
Charge (2022)|4
Wing It! (2023)|4
Coffee Run (2020)|3
Caminandes: Llama Drama (2013)|2
Caminandes: Gran Dillama (2013)|2
Caminandes: Llamigos (2016)|3
Nosferatu (1922)|94
Metropolis (1927)|148
The General (1926)|79
Sherlock Jr. (1924)|45
The Kid (1921)|68
Safety Last! (1923)|74
The Gold Rush (1925)|95
A Trip to the Moon (1902)|13
The Cabinet of Dr. Caligari (1920)|76
Night of the Living Dead (1968)|96
His Girl Friday (1940)|92
Charade (1963)|113
Plan 9 from Outer Space (1957)|79
Carnival of Souls (1962)|78
Detour (1945)|68
EOF
# Tears of Steel itself (12 minutes, 720p), with its English subtitles: the player's screenshot.
TOS="$CACHE/tears_of_steel_720p.mov"
if [ ! -f "$TOS" ]; then
  curl -fL --progress-bar -o "$TOS.part" https://download.blender.org/demo/movies/ToS/tears_of_steel_720p.mov
  mv "$TOS.part" "$TOS"
fi
[ -f "$CACHE/tos-en.srt" ] || curl -fsSL -o "$CACHE/tos-en.srt" https://download.blender.org/demo/movies/ToS/subtitles/TOS-en.srt
mkdir -p "$M/Films/Tears of Steel (2012)"
ln -s "$TOS" "$M/Films/Tears of Steel (2012)/Tears of Steel (2012).mov"
cp "$CACHE/tos-en.srt" "$M/Films/Tears of Steel (2012)/Tears of Steel (2012).en.srt"

# ---- Series: public-domain and CC-licensed shows, a few episodes each ----------------------------------------------
while IFS='|' read -r show seasons episodes minutes; do
  for s in $(seq 1 "$seasons"); do
    for e in $(seq 1 "$episodes"); do
      standin "$minutes" "$M/Series/$show/Season $s/$(printf '%s S%02dE%02d.mp4' "${show% (*}" "$s" "$e")"
    done
  done
done <<'EOF'
Bonanza (1959)|2|6|49
The Beverly Hillbillies (1962)|1|8|25
Sherlock Holmes (1954)|1|8|26
Flash Gordon (1954)|1|6|26
The Lucy Show (1962)|1|6|25
One Step Beyond (1959)|1|6|25
Pioneer One (2010)|1|6|30
EOF

# Bonanza S02E03 "Badge Without Honor" itself (public domain, the Internet Archive's Bonanza_pd), for Skip intro over
# its title card (1:48) and Up next over its last scene (48:00). This print has no opening titles or end credits, so
# chapters mark those (chapters come before what the sound would give, and finding intros is off in the demo).
BONANZA="$CACHE/bonanza-s02e03.mkv"
if [ ! -f "$BONANZA" ]; then
  if [ ! -f "$CACHE/bonanza-s02e03.mp4" ]; then
    curl -fL --progress-bar -o "$CACHE/bonanza-s02e03.mp4.part" https://archive.org/download/Bonanza_pd/BonanzaS02e03.mp4
    mv "$CACHE/bonanza-s02e03.mp4.part" "$CACHE/bonanza-s02e03.mp4"
  fi
  chapter() { printf '[CHAPTER]\nTIMEBASE=1/1000\nSTART=%s\nEND=%s\ntitle=%s\n' "$1" "$2" "$3"; }
  { echo ';FFMETADATA1'; chapter 0 102500 Teaser; chapter 102500 113000 Intro; chapter 113000 2880000 'Badge Without Honor'
    chapter 2880000 2892900 Credits; } > "$WORK/chapters.txt"
  "$FF" -nostdin -v error -y -i "$CACHE/bonanza-s02e03.mp4" -i "$WORK/chapters.txt" -map 0 -map_chapters 1 -c copy \
    -f matroska "$BONANZA.part"
  mv "$BONANZA.part" "$BONANZA"
fi
rm "$M/Series/Bonanza (1959)/Season 2/Bonanza S02E03.mp4"
ln -s "$BONANZA" "$M/Series/Bonanza (1959)/Season 2/Bonanza S02E03.mkv"

# ---- Music: silent stand-ins tagged as CC-licensed albums (covers and artists are looked up online) ----------------
song() { # song <file> <minutes:seconds> <artist> <album> <year> <track> <title> [genre]
  local file="$1" length="$2"
  local secs=$(( 10#${length%%:*} * 60 + 10#${length##*:} ))
  local cached="$CACHE/stand-ins/song-$secs.mp3"
  [ -f "$cached" ] || "$FF" -nostdin -v error -y -f lavfi -i "anullsrc=r=22050:cl=mono" -t "$secs" -c:a libmp3lame -b:a 8k "$cached"
  mkdir -p "$(dirname "$file")"
  "$FF" -nostdin -v error -y -i "$cached" -c copy -id3v2_version 3 -metadata artist="$3" -metadata album_artist="$3" \
    -metadata album="$4" -metadata date="$5" -metadata track="$6" -metadata title="$7" -metadata genre="${8:-}" "$file"
}
album() { # album <artist> <album> <year> <genre>, then "length|title" lines on stdin
  local n=0
  while IFS='|' read -r length title; do
    n=$((n + 1))
    song "$M/Music/$1/$2/$(printf '%02d' $n) $title.mp3" "$length" "$1" "$2" "$3" "$n" "$title" "$4"
  done
}
album "Nine Inch Nails" "The Slip" 2008 "Industrial Rock" <<'EOF'
1:39|999,999
3:46|1,000,000
4:31|Letting You
4:46|Discipline
4:58|Echoplex
4:57|Head Down
5:31|Lights in the Sky
6:55|Corona Radiata
4:36|The Four of Us Are Dying
4:59|Demon Seed
EOF
album "Nine Inch Nails" "Ghosts I–IV" 2008 "Ambient" <<'EOF'
2:48|1 Ghosts I
2:16|2 Ghosts I
2:52|3 Ghosts I
2:19|4 Ghosts I
2:19|5 Ghosts I
3:45|6 Ghosts I
1:58|7 Ghosts I
3:02|8 Ghosts I
2:51|9 Ghosts I
EOF
album "Kimiko Ishizaka" "Open Goldberg Variations" 2012 "Classical" <<'EOF'
4:04|Aria
1:58|Variatio 1 a 1 Clav.
1:40|Variatio 2 a 1 Clav.
2:13|Variatio 3 a 1 Clav. Canone all'Unisuono
1:06|Variatio 4 a 1 Clav.
1:23|Variatio 5 a 1 ô vero 2 Clav.
EOF
album "Brad Sucks" "I Don't Know What I'm Doing" 2003 "Indie Rock" <<'EOF'
3:39|Making Me Nervous
3:02|Overreacting
3:33|Fixing My Brain
3:10|Look Away
3:29|Borderline
3:35|Dropping Out of School
EOF
album "Jonathan Coulton" "Thing a Week One" 2006 "Pop" <<'EOF'
3:44|The Future Soon
4:01|Code Monkey
3:23|Skullcrusher Mountain
3:15|Mandelbrot Set
EOF

# ---- Made-up TV channels and radio stations, served from here (logos and the guide are written by the browser script)
mkdir -p "$WORK/files"
(cd "$WORK/files" && exec python3 -m http.server 5186 --bind 127.0.0.1) > "$WORK/files.log" 2>&1 &
FILES_PID=$!

# The live channel: the rocket leaving the pad, 4 seconds of it over and over (images.nasa.gov; only that part is
# fetched). In these seconds the logos on the rocket are out of the picture.
LAUNCH="$CACHE/launch.mp4"
if [ ! -f "$LAUNCH" ]; then
  "$FF" -nostdin -v error -y -ss 44 -t 4 -i "https://images-assets.nasa.gov/video/KSC-20221116--MH-FMX-01-0001-Artemis_1_slowmo_liftoff-3314595/KSC-20221116--MH-FMX-01-0001-Artemis_1_slowmo_liftoff-3314595~large.mp4" \
    -f lavfi -i "anullsrc=r=48000:cl=stereo" -shortest -map 0:v:0 -map 1:a -r 25 -c:v libx264 -crf 16 -g 50 -pix_fmt yuv420p \
    -c:a aac -f mp4 "$LAUNCH.part"
  mv "$LAUNCH.part" "$LAUNCH"
fi
mkdir -p "$WORK/files/live"
"$FF" -nostdin -v error -re -stream_loop -1 -i "$LAUNCH" -c copy -f hls -hls_time 2 -hls_list_size 10 -hls_flags delete_segments \
  "$WORK/files/live/science-now.m3u8" > "$WORK/live.log" 2>&1 &
LIVE_PID=$!

# The radio stick: made-up DAB+ stations (the browser script draws their pictures, in "colour"), two of them on FM too.
mkdir -p "$WORK/radio"
"$FF" -nostdin -v error -y -f lavfi -i "anullsrc=r=48000:cl=stereo" -t 10 -c:a libmp3lame -b:a 128k "$WORK/radio/silence.mp3"
python3 - "$WORK/radio/radio.json" <<'EOF'
import json, sys
stations = [l.split("|") for l in """Jazz Lounge|#78350f|Velvet Harbour - Midnight Ferry
Classical 24|#312e81|Bach - Goldberg Variations: Aria
Indie Wave|#0e7490|Paper Lanterns - Northbound
Chill Out|#065f46|Slow Tide - Low Sun
Talk Radio|#7c2d12|The Morning Table
Hits FM|#9d174d|Neon Arcade - Hold the Line Open
Rock Cellar|#991b1b|Iron Orchard - Gravel Road
Soul Kitchen|#a16207|The Copper Tones - Sunday Best
Folk Radio|#4d7c0f|Hollow Oak - Two Rivers
Electric|#6d28d9|Kilowatt - Pulse
Kids Radio|#c2410c|The Counting Song
World Beat|#0369a1|Sol y Sal - Bahía
News Radio|#1e3a8a|News at the top of the hour
Golden Years|#854d0e|The Moonbeams - Dance With Me
Country Road|#57534e|Dusty Miles - Long Way Home
Student FM|#be185d|Demo Night: new bands""".splitlines()]
sid = lambda i: f"{0x8A01 + i:04X}"
services = [{"sid": sid(i), "label": n, "dls": t, "colour": c, "mp3": "silence.mp3", "slide": f"{sid(i)}.png"}
            for i, (n, c, t) in enumerate(stations)]
json.dump({
    "devices": [{"key": "sim:radio", "name": "RTL-SDR"}],
    "fm": [{"frequencyMhz": f, "pi": sid(i), "name": stations[i][0][:8], "text": stations[i][2]} for f, i in ((92.4, 5), (98.1, 0))],
    "dab": [{"channel": "11C", "label": "Demo 1", "snr": 14, "services": services[:8]},
            {"channel": "12C", "label": "Demo 2", "snr": 13, "services": services[8:]}],
}, open(sys.argv[1], "w"))
EOF

# ---- The image, with this demo library and no real hardware -------------------------------------------------------------
echo '{"devices":[]}' > "$WORK/no-devices.json"
docker rm -fv stroopwafelcast-shots >/dev/null 2>&1 || true
docker pull -q "$IMAGE" >/dev/null || true
WEB=()
if [ -n "${SHOTS_WEB:-}" ]; then
  (cd "$ROOT/web" && npm run build >"$WORK/web-build.log" 2>&1) || { tail -20 "$WORK/web-build.log" >&2; exit 1; }
  WEB=(-v "$ROOT/web/dist:/app/wwwroot:ro")
fi
docker run -d --name stroopwafelcast-shots --network host -v "$WORK:$WORK" -v "$CACHE:$CACHE:ro" ${WEB[@]+"${WEB[@]}"} \
  -e PUID="$(id -u)" -e PGID="$(id -g)" -e TZ=Europe/Amsterdam -e ASPNETCORE_HTTP_PORTS=5185 \
  -e STROOPWAFELCAST_DATA_DIR="$WORK/data" -e StroopwafelCast__Scan__IntervalHours=0 \
  -e StroopwafelCast__LiveTv__Tuners__Simulate="$WORK/no-devices.json" \
  -e StroopwafelCast__Radio__Tuners__Simulate="$WORK/radio/radio.json" \
  -e StroopwafelCast__Discovery__Enabled=false "$IMAGE" >/dev/null
for _ in $(seq 1 120); do curl -sf http://localhost:5185/api/setup/status >/dev/null 2>&1 && break; sleep 1; done

(cd "$ROOT/web" && env -u DBUS_SESSION_BUS_ADDRESS BASE=http://localhost:5185 OUT="$OUT" MEDIA="$M" FILES="$WORK/files" \
  FILES_URL=http://127.0.0.1:5186 RADIO="$WORK/radio" node e2e/screenshots.mjs) || { docker logs --tail 40 stroopwafelcast-shots >&2; exit 1; }
echo "Screenshots: $OUT"
[ -n "${SHOTS_KEEP:-}" ] && echo "Still running: http://localhost:5185 (alex / demo-password). Afterwards: docker rm -fv stroopwafelcast-shots; rm -rf $WORK"
true
