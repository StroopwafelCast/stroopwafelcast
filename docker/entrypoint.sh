#!/bin/sh
# Starts StroopwafelCast without root: as PUID:PGID (default 1000:1000), owning /config, and in the groups that own the
# devices passed in (/dev/dri: the GPU, /dev/dvb: TV tuners, /dev/bus/usb: RTL-SDR sticks), so they work without
# group_add. Started with `user:` (not root), it runs the app as that user and changes nothing.
set -eu

if [ "$(id -u)" != "0" ]; then
  exec "$@"
fi

PUID="${PUID:-1000}"
PGID="${PGID:-1000}"

mkdir -p /config
if [ "$(stat -c %u:%g /config)" != "$PUID:$PGID" ]; then
  echo "StroopwafelCast: /config now belongs to $PUID:$PGID"
  chown -R "$PUID:$PGID" /config
fi

groups="$PGID"
for dev in /dev/dri/* /dev/dvb/*/* /dev/bus/usb/*/*; do
  [ -c "$dev" ] || continue
  gid="$(stat -c %g "$dev")"
  # Never the root group: a device only root may open needs a udev rule on the host (see docs/guide/tv-and-radio-sticks.md).
  [ "$gid" = "0" ] && continue
  case ",$groups," in
    *",$gid,"*) ;;
    *) groups="$groups,$gid" ;;
  esac
done

exec setpriv --reuid="$PUID" --regid="$PGID" --groups="$groups" --inh-caps=-all "$@"
