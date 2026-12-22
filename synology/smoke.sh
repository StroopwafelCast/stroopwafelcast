#!/usr/bin/env bash
# Tests the Synology package without a NAS: unpacks it as DSM does, in a bare Debian 12 (the glibc of DSM 7.2, and none
# of the libraries), and starts and stops it with DSM's variables as a user that is not root. It does not test DSM
# itself: the installation, the firewall, the permissions and the graphics.
#   Usage: synology/smoke.sh <package.spk> <version>
set -euo pipefail
SPK="$(realpath "$1")" VERSION="$2"
NAME="synology-smoke-$$" PORT="${PORT:-18097}"
fail() { echo "FAILED: $*" >&2; docker exec "$NAME" sh -c 'cat /pkg/var/output.log; tail -n 50 /pkg/var/data/logs/*' >&2 || true; exit 1; }
trap 'docker rm -f "$NAME" > /dev/null 2>&1 || true' EXIT

docker run -d --name "$NAME" -p "127.0.0.1:$PORT:8097" -v "$SPK:/package.spk:ro" debian:bookworm-slim sleep 900 > /dev/null
docker exec "$NAME" sh -ec '
  mkdir -p /spk /pkg/target /pkg/var /pkg/tmp /pkg/home
  tar -xf /package.spk -C /spk
  [ "$(md5sum /spk/package.tgz | cut -d" " -f1)" = "$(sed -n "s/^checksum=\"\(.*\)\"/\1/p" /spk/INFO)" ]
  grep -Eq "^version=\"[0-9.]+-[0-9]+\"$" /spk/INFO
  ! grep -q @ /spk/INFO
  for f in LICENSE PACKAGE_ICON.PNG PACKAGE_ICON_256.PNG conf/privilege conf/resource WIZARD_UIFILES/install_uifile.sh WIZARD_UIFILES/upgrade_uifile.sh; do test -s /spk/$f; done
  for s in preinst postinst preuninst postuninst preupgrade postupgrade start-stop-status; do test -x /spk/scripts/$s; done
  tar -xzf /spk/package.tgz -C /pkg/target
  test -s /pkg/target/ui/stroopwafelcast.sc; test -s /pkg/target/ui/images/stroopwafelcast-64.png
  chown -R 4242:4242 /pkg' || fail "the package's files"

package() {
  docker exec -u 4242:4242 -e SYNOPKG_PKGNAME=stroopwafelcast -e SYNOPKG_PKGDEST=/pkg/target -e SYNOPKG_PKGVAR=/pkg/var \
    -e SYNOPKG_PKGTMP=/pkg/tmp -e SYNOPKG_PKGHOME=/pkg/home -e SYNOPKG_TEMP_LOGFILE=/pkg/tmp/message "$NAME" /spk/scripts/start-stop-status "$1"
}
status() { local code=0; package status || code=$?; [ "$code" = "$1" ] || fail "status is $code, not $1"; }
healthy() {
  for _ in $(seq 60); do
    if curl -fs -m 5 "http://127.0.0.1:$PORT/api/health" | grep -q "\"version\":\"$VERSION\""; then return; fi
    sleep 0.5
  done
  fail "no answer"
}

# The wizard always has a folder, an upgrade starts with the one of the installation, and the permission uses it.
docker exec "$NAME" sh -c 'mkdir -p /var/packages && ln -s /pkg /var/packages/stroopwafelcast'
wizard() {
  docker exec -u 4242:4242 -e SYNOPKG_TEMP_LOGFILE=/pkg/tmp/wizard "$NAME" "/spk/WIZARD_UIFILES/$1_uifile.sh" &&
    docker exec "$NAME" cat /pkg/tmp/wizard | jq -r ".[0].items[0].subitems[0].$2"
}
values() { wizard "$1" 'store.data | map(.[1]) | join(",")'; }
[ "$(wizard install defaultValue) $(values install)" = "video video" ] || fail "the wizard without shared folders"
tip() { wizard install defaultValue > /dev/null; docker exec "$NAME" grep -c "<b>homes</b>" /pkg/tmp/wizard || true; }
[ "$(tip)" = 0 ] || fail "the tip about homes without homes"
docker exec "$NAME" sh -c 'cd / && mkdir -p volume1/homes volume1/docker volume1/@appdata "volume1/#recycle" "volume1/Made-up films" volume2/music'
[ "$(wizard install defaultValue) $(values install)" = "video video,Made-up films,docker,homes,music" ] || fail "the wizard's folders: $(values install)"
[ "$(tip)" = 1 ] || fail "the tip about homes"
docker exec -u 4242:4242 -e SYNOPKG_PKGVAR=/pkg/var -e wizard_share="Made-up films" "$NAME" /spk/scripts/postinst || fail "postinst"
[ "$(wizard upgrade defaultValue)" = "Made-up films" ] || fail "the upgrade wizard"
docker exec "$NAME" mkdir /volume1/video
[ "$(values upgrade)" = "Made-up films,docker,homes,music,video" ] || fail "the wizard with a video folder: $(values upgrade)"
key="$(wizard install key)"
docker exec "$NAME" cat /spk/conf/resource |
  jq -e --arg name "{{$key}}" '."data-share".shares[0] | .name == $name and .once and .permission == {"ro": ["stroopwafelcast"]}' > /dev/null || fail "conf/resource"

status 3
package start || fail "start"
status 0
healthy
curl -fs "http://127.0.0.1:$PORT/" | grep -q '<div id="root">' || fail "the web app"
docker exec -u 4242:4242 "$NAME" sh -c 'cat /pkg/var/data/logs/*' | grep -iE "ffmpeg.*not found|unhandled" && fail "the log has errors"

# Each tool and driver loads with only the package's own libraries.
docker exec -u 4242:4242 -e LD_LIBRARY_PATH=/pkg/target/ffmpeg/lib:/pkg/target/lib "$NAME" sh -ec '
  cd /pkg/target/ffmpeg
  ./ffprobe -version | head -1
  ./ffmpeg -v error -f lavfi -i testsrc2=d=1:s=320x180 -c:v libx264 -f null -
  ./vainfo --help > /dev/null
  # Where libva looks for the graphics drivers (pack.sh).
  dri="$(grep -aoE "/var/packages/[a-z/-]+/dri" lib/libva.so.2)"
  for driver in iHD i965 radeonsi; do test -s "$dri/${driver}_drv_video.so"; done
  # Every library but glibc comes from the package: this Debian has a few that DSM may not have.
  for f in ffmpeg ffprobe vainfo lib/dri/*_drv_video.so ../lib/*.so* ../app/*.so ../app/StroopwafelCast.Api; do
    if ldd "$f" 2> /dev/null | grep "=>" | grep -vE "=> /pkg/|/(libc|libm|libdl|librt|libpthread|libresolv|ld-linux-x86-64)\.so"; then
      echo "$f needs these from the system"; exit 1
    fi
  done' || fail "ffmpeg"

package stop || fail "stop"
status 3
# The brackets keep the search from finding itself.
docker exec "$NAME" sh -c '! grep -ls "[S]troopwafelCast.Api" /proc/[0-9]*/cmdline' || fail "it still runs"
# A PID file from before a power cut: DSM must see that it does not run, and start it again with its data.
docker exec -u 4242:4242 "$NAME" sh -c 'echo 1 > /pkg/var/stroopwafelcast.pid'
status 1
package start || fail "start again"
healthy
package stop

# When it cannot start, DSM hears that, with a reason to show.
docker exec "$NAME" sh -c 'chmod 500 /pkg/var/data; mv /pkg/var/data/logs /pkg/logs'
if package start > /dev/null; then fail "it says that it started without its data"; fi
docker exec "$NAME" test -s /pkg/tmp/message || fail "no reason for Package Center"
status 3
echo "The package works: $(basename "$SPK")"
