#!/usr/bin/env bash
# Headless UI smoke test. Starts an isolated API (fresh temp data dir, port 5181) and Vite (port 5174),
# runs web/e2e/walkthrough.mjs with headless Chromium, writes screenshots, then stops both servers.
# Never touches ./data or the real display.
#   Usage: scripts/e2e.sh [screenshot-dir]
#   E2E_IMAGE=stroopwafelcast:dev scripts/e2e.sh: the same walkthrough against the Docker image instead (API and web app
#   from the container on port 5181, as a friend runs it: Production, the image's ffmpeg, the entrypoint's user).
#   E2E_WORK=dir: the work dir (media, data, the API's and fakes' logs) instead of a temp one (CI keeps its logs).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
export PATH="$HOME/.nvm/versions/node/v26.13.0/bin:$PATH" MSBUILDDISABLENODEREUSE=1
WORK="${E2E_WORK:-$(mktemp -d)}"
mkdir -p "$WORK"
OUT="${1:-$WORK/shots}"
M="$WORK/media"
mkdir -p "$OUT" "$M/Films/Big Buck (2008)" "$M/Films/Second Movie (2010)" "$M/Films/Trailer Only/Trailers" \
  "$M/Series/Example Show/Season 1" "$M/Series/Example Show/Season 2" "$M/Series/Example Show/Specials" \
  "$M/Series/Example Show/Featurettes" "$M/Other/Something (2001)"
cleanup() {
  [ -n "${E2E_IMAGE:-}" ] && docker rm -f stroopwafelcast-e2e >/dev/null 2>&1
  kill "${BUILD_PID:-}" "${API_PID:-}" "${WEB_PID:-}" "${TMDB_PID:-}" "${IPTV_PID:-}" "${JELLYFIN_PID:-}" "${PLEX_PID:-}" 2>/dev/null || true; wait 2>/dev/null || true; rm -rf "$WORK/data"
}
trap cleanup EXIT
# The API builds while the media is made (on CI's two cores that's about a minute sooner); it starts with --no-build.
if [ -z "${E2E_IMAGE:-}" ]; then
  dotnet build "$ROOT/src/StroopwafelCast.Api" -nologo -v q > "$WORK/build.log" 2>&1 &
  BUILD_PID=$!
fi

# Tiny real media so scanning, probing, images and playback are exercised. Falls back to empty files.
# Keyframes every 2 s (-g 48 at 24 fps), so converted streams can start near any point.
FF="$ROOT/.tools/ffmpeg/ffmpeg"
clip() { # [SIZE=WxH] clip <seconds> <output> [extra inputs ... --] <encoder args...>
  local seconds="$1" out="$2"; shift 2
  local inputs=()
  if [ "${1:-}" = "-i" ]; then while [ "$1" != "--" ]; do inputs+=("$1"); shift; done; shift; fi
  if [ -x "$FF" ]; then
    "$FF" -nostdin -v error -y -f lavfi -i "testsrc2=size=${SIZE:-320x180}:rate=24:duration=$seconds" \
      -f lavfi -i "sine=frequency=440:duration=$seconds" "${inputs[@]}" "$@" -g 48 "$out"
  else
    : > "$out"
  fi
}
H264=(-c:v libx264 -pix_fmt yuv420p -c:a aac)
# A sidecar in Windows-1252 (é), the way old .srt files are.
printf '1\r\n00:00:00,500 --> 00:00:15,000\r\nCaf\351 au lait\r\n' > "$M/Films/Big Buck (2008)/Big Buck (2008).en.srt"
printf '1\n00:00:00,500 --> 00:00:15,000\nFrom inside the file\n' > "$WORK/embedded.srt"
# Big Buck: 720p (the Quality menu has sizes below it) with a Blu-ray (PGS) subtitle, a white box from 1 to 15 s on a
# 1920×1080 canvas, to burn in. -copyts keeps the subtitle at its own times.
(cd "$ROOT/web" && node e2e/make-pgs.mjs "$WORK/box.sup" 1920 1080 660 900 600 80 1 15)
SIZE=1280x720 clip 20 "$M/Films/Big Buck (2008)/Big Buck (2008).mkv" -i "$WORK/box.sup" -- \
  -copyts -map 0:v -map 1:a -map 2:s "${H264[@]}" -c:s copy -metadata:s:s:0 language=dut
clip 120 "$M/Films/Second Movie (2010)/Second.Movie.2010.1080p.BluRay.x264.mp4" -c:v libx264 -pix_fmt yuv420p -c:a ac3
clip 2 "$M/Films/Trailer Only/Trailers/Trailer Only trailer.mkv" "${H264[@]}"
# S01E01 has chapters, the last its end credits (Up next comes up there).
printf ';FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=8000\ntitle=Cold Open\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=8000\nEND=17500\ntitle=Part One\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=17500\nEND=20000\ntitle=End Credits\n' > "$WORK/chapters.txt"
clip 20 "$M/Series/Example Show/Season 1/Example Show S01E01 - Pilot.mkv" -i "$WORK/embedded.srt" -f ffmetadata -i "$WORK/chapters.txt" -- \
  -map 0:v -map 1:a -map 2:s -map_chapters 3 "${H264[@]}" -c:s srt -metadata:s:s:0 language=eng
clip 20 "$M/Series/Example Show/Season 1/Example Show S01E02 - The Second One.mkv" "${H264[@]}"
clip 20 "$M/Series/Example Show/Season 2/Example.Show.S02E01.720p.WEB-DL.x264.mkv" -c:v libx265 -x265-params log-level=error -c:a aac
clip 2 "$M/Series/Example Show/Season 2/Example Show - Bonus Movie.mkv" "${H264[@]}"
clip 2 "$M/Series/Example Show/Specials/Example Show S00E01 - Behind It All.mkv" "${H264[@]}"
# A series-level extras folder (a miniseries' shape): played from the show's Extras.
clip 4 "$M/Series/Example Show/Featurettes/Making Of.mkv" "${H264[@]}"
: > "$M/Other/Something (2001)/Something.mkv" # empty: ffprobe fails on it
# Slow Line: 240 s of 720p noise at ~8 Mbps with AC-3 (converted, so it's fed through MSE), copied into the library at
# the end of the walkthrough and played over a throttled connection: Auto lowers the quality, climbs back, lowers again.
if [ -x "$FF" ]; then
  "$FF" -nostdin -v error -y -f lavfi -i "testsrc2=size=1280x720:rate=24:duration=240,noise=alls=30:allf=t" \
    -f lavfi -i "sine=frequency=440:duration=240" -c:v libx264 -preset ultrafast -b:v 8M -maxrate 8M -bufsize 8M \
    -pix_fmt yuv420p -c:a ac3 -g 48 "$WORK/slow-line.mkv"
fi
# Intro Show: three episodes sharing an intro, copied into Series at the Skip intro step (see make-intros.mjs).
[ -x "$FF" ] && (cd "$ROOT/web" && node e2e/make-intros.mjs "$FF" "$WORK/intro-show")
# A tiny DVD with menus (dvdauthor), copied into Films near the end: its menu is played in the browser.
bash "$ROOT/scripts/make-test-dvd.sh" "$WORK/dvd"
if [ -x "$FF" ]; then
  "$FF" -v error -y -f lavfi -i "testsrc2=size=600x900" -frames:v 1 "$M/Films/Big Buck (2008)/folder.jpg"
  "$FF" -v error -y -f lavfi -i "smptebars=size=600x900" -frames:v 1 "$M/Series/Example Show/folder.jpg"
  "$FF" -v error -y -f lavfi -i "mandelbrot=size=600x900" -frames:v 1 "$WORK/tmdb-image.jpg"
fi

# Live TV: 60 s of 2-second HLS segments, served as live channels by a fake IPTV provider (5192 with CORS, 5193 without).
mkdir -p "$WORK/hls"
if [ -x "$FF" ]; then
  clip 60 "$WORK/hls/seg.m3u8" "${H264[@]}" -f hls -hls_time 2 -hls_list_size 0 -hls_segment_filename "$WORK/hls/seg%03d.ts"
fi
# Channels StroopwafelCast converts: raw MPEG-TS (H.264 progressive with MP2 sound, copied; interlaced MPEG-2, transcoded) and
# HEVC + AC-3 HLS (2 s segments), 60 s each.
mkdir -p "$WORK/iptv/hevc"
if [ -x "$FF" ]; then
  LIVE_SRC=(-f lavfi -i "testsrc2=size=320x180:rate=25:duration=60" -f lavfi -i "sine=frequency=550:duration=60")
  "$FF" -nostdin -v error -y "${LIVE_SRC[@]}" -c:v libx264 -preset ultrafast -pix_fmt yuv420p -g 25 -c:a mp2 -b:a 128k -f mpegts "$WORK/iptv/h264.ts"
  "$FF" -nostdin -v error -y "${LIVE_SRC[@]}" -c:v mpeg2video -flags +ilme+ildct -top 1 -g 12 -c:a mp2 -b:a 128k -f mpegts "$WORK/iptv/mpeg2.ts"
  "$FF" -nostdin -v error -y "${LIVE_SRC[@]}" -c:v libx265 -preset ultrafast -x265-params log-level=error:keyint=50:min-keyint=50 -pix_fmt yuv420p \
    -c:a ac3 -b:a 128k -f hls -hls_time 2 -hls_list_size 0 -hls_segment_type mpegts -hls_segment_filename "$WORK/iptv/hevc/seg%03d.ts" "$WORK/iptv/hevc/index.m3u8"
fi
# Music: an album with a cover, a single in the artist's folder, an untagged collection folder and a playlist file.
song() { # song <output> [ffmpeg -metadata args...]: a 4 s tone as an MP3 with these tags
  local out=$1; shift
  mkdir -p "$(dirname "$out")"
  [ -x "$FF" ] && "$FF" -nostdin -v error -y -f lavfi -i "sine=frequency=440:duration=4" -ac 2 -c:a libmp3lame -b:a 96k -id3v2_version 3 "$@" "$out"
}
ALBUM="$M/Music/Test Band/First Album"
for n in 1 2 3; do
  title=$(echo "One Two Three" | cut -d' ' -f$n)
  song "$ALBUM/0$n $title.mp3" -metadata title="$title" -metadata artist="Test Band" -metadata album="First Album" -metadata track=$n -metadata date=2020 -metadata genre=Pop
  # Synced lyrics next to each song (LRCLIB is off here).
  printf '[ar:Test Band]\n[00:00.00]First line of %s\n[00:01.50]Second line\n[00:03.00]Third line\n' "$title" > "$ALBUM/0$n $title.lrc"
done
[ -f "$WORK/tmdb-image.jpg" ] && cp "$WORK/tmdb-image.jpg" "$ALBUM/cover.jpg"
song "$M/Music/Test Band/Test Band - Single Song.mp3" -metadata title="Single Song" -metadata artist="Test Band" -metadata date=2021
song "$M/Music/Kerst/Someone - Holiday.mp3"
song "$M/Music/Kerst/Another - Winter.mp3"
song "$M/Music/Kerst/Third - Snow.mp3"
mkdir -p "$M/Music/playlists"
printf '#EXTM3U\n../Test Band/First Album/02 Two.mp3\n../Kerst/Someone - Holiday.mp3\n' > "$M/Music/playlists/Mix.m3u"
# Internet radio for the fake provider: a tone as a 128 kbps MP3 it loops like an Icecast stream.
[ -x "$FF" ] && "$FF" -nostdin -v error -y -f lavfi -i "sine=frequency=330:duration=20" -ac 2 -c:a libmp3lame -b:a 128k "$WORK/radio.mp3"
(cd "$ROOT/web" && CORS_PORT=5192 NOCORS_PORT=5193 RADIO="$WORK/radio.mp3" HLS="$WORK/hls" TS="$WORK/iptv" IMAGE="$( [ -f "$WORK/tmdb-image.jpg" ] && echo "$WORK/tmdb-image.jpg")" exec node e2e/fake-iptv.mjs) > "$WORK/iptv.log" 2>&1 &
IPTV_PID=$!

# TV tuners: a simulated two-tuner stick (the real one is never touched): three multiplexes, looped (e2e/make-dvb.mjs).
mkdir -p "$WORK/tuner"
if [ -x "$FF" ]; then (cd "$ROOT/web" && node e2e/make-dvb.mjs "$FF" "$WORK/tuner"); else echo '{"devices":[]}' > "$WORK/tuner/tuners.json"; fi
# Radio: a simulated RTL-SDR (real FM I/Q through StroopwafelCast's demodulator; DAB+ from MP3s), e2e/make-radio.mjs.
mkdir -p "$WORK/radio"
if [ -x "$FF" ]; then (cd "$ROOT/web" && node e2e/make-radio.mjs "$FF" "$WORK/radio"); else echo '{"devices":[]}' > "$WORK/radio/radio.json"; fi

# A fake TMDB (never the real one, even though Development loads the user-secrets key).
(cd "$ROOT/web" && PORT=5191 IMAGE="$( [ -f "$WORK/tmdb-image.jpg" ] && echo "$WORK/tmdb-image.jpg")" exec node e2e/fake-tmdb.mjs) > "$WORK/tmdb.log" 2>&1 &
TMDB_PID=$!

# A fake Jellyfin to import watch history from (its paths are its own mount; sizes come from the media here).
(cd "$ROOT/web" && PORT=5194 MEDIA="$M" exec node e2e/fake-jellyfin.mjs) > "$WORK/jellyfin.log" 2>&1 &
JELLYFIN_PID=$!
# A fake plex.tv and Plex server in one (the sign-in's page approves at once), for the Plex import.
(cd "$ROOT/web" && PORT=5195 MEDIA="$M" exec node e2e/fake-plex.mjs) > "$WORK/plex.log" 2>&1 &
PLEX_PID=$!

SETTINGS=(STROOPWAFELCAST_DATA_DIR="$WORK/data" StroopwafelCast__Scan__IntervalHours=0 StroopwafelCast__Scan__CheckFoldersSeconds=2
  StroopwafelCast__Scan__WatchQuietSeconds=1 StroopwafelCast__Scan__WatchSettleSeconds=3
  StroopwafelCast__LiveTv__Tuners__Simulate="$WORK/tuner/tuners.json" StroopwafelCast__Radio__Tuners__Simulate="$WORK/radio/radio.json"
  StroopwafelCast__Import__PlexTvUrl=http://localhost:5195/ StroopwafelCast__Import__PlexAuthUrl=http://localhost:5195/auth
  StroopwafelCast__Tmdb__ApiKey=e2e StroopwafelCast__Tmdb__BaseUrl=http://localhost:5191/3/ StroopwafelCast__Tmdb__ImageBaseUrl=http://localhost:5191/t/p/
  StroopwafelCast__MusicInfo__Enabled=false StroopwafelCast__Discs__MinExtraSeconds=2.5
  StroopwafelCast__Discovery__Enabled=false)
# The walkthrough expects NVENC's limits (6 conversions at once); without a GPU (CI) the CPU gets as many.
if ! command -v nvidia-smi >/dev/null 2>&1; then SETTINGS+=(StroopwafelCast__Transcoding__MaxTranscodes=6); fi
if [ -n "${E2E_IMAGE:-}" ]; then
  # The work dir at the same path inside (media, simulators, data), the host's network for the fakes, this user.
  DOCKER_ENV=()
  for setting in "${SETTINGS[@]}"; do DOCKER_ENV+=(-e "$setting"); done
  # The GPU too when Docker can pass it (the walkthrough expects NVENC's limits: the CPU converts only 2 at a time).
  if docker info --format '{{json .Runtimes}}' 2>/dev/null | grep -q nvidia; then DOCKER_ENV+=(--gpus all); fi
  docker rm -f stroopwafelcast-e2e >/dev/null 2>&1 || true
  docker run --rm --name stroopwafelcast-e2e --network host -v "$WORK:$WORK" -e PUID="$(id -u)" -e PGID="$(id -g)" \
    -e ASPNETCORE_HTTP_PORTS=5181 "${DOCKER_ENV[@]}" "$E2E_IMAGE" > "$WORK/api.log" 2>&1 &
  API_PID=$!
  BASE=http://localhost:5181
else
  wait "$BUILD_PID" || { echo "The API didn't build:" >&2; tail -30 "$WORK/build.log" >&2; exit 1; }
  BUILD_PID=
  env ASPNETCORE_ENVIRONMENT=Development StroopwafelCast__FfmpegDir="$ROOT/.tools/ffmpeg" "${SETTINGS[@]}" \
    dotnet run --project "$ROOT/src/StroopwafelCast.Api" --no-build --no-launch-profile --urls http://localhost:5181 > "$WORK/api.log" 2>&1 &
  API_PID=$!
  (cd "$ROOT/web" && STROOPWAFELCAST_API_URL=http://localhost:5181 exec node node_modules/vite/bin/vite.js --port 5174 --strictPort) > "$WORK/vite.log" 2>&1 &
  WEB_PID=$!
  BASE=http://localhost:5174
fi

for _ in $(seq 1 120); do curl -sf "$BASE/api/setup/status" >/dev/null 2>&1 && break; sleep 1; done
for _ in $(seq 1 30); do curl -sf http://localhost:5192/playlist.m3u >/dev/null 2>&1 && break; sleep 0.5; done
# No D-Bus: headless Chromium would otherwise join the desktop's media controls (MPRIS), show up in its media widget
# and take play/pause from it, pausing the walkthrough's videos whenever something plays on the desktop.
(cd "$ROOT/web" && env -u DBUS_SESSION_BUS_ADDRESS BASE="$BASE" OUT="$OUT" MEDIA="$WORK/media" IPTV=http://localhost:5192 JELLYFIN=http://localhost:5194 node e2e/walkthrough.mjs) || { echo "API log: $WORK/api.log" >&2; tail -30 "$WORK/api.log" >&2; exit 1; }
echo "Screenshots: $OUT"
