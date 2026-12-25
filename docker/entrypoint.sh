#!/bin/sh
# Starts StroopwafelCast without root: as PUID:PGID (default 1000:1000), owning /config, and in the groups that own the
# devices passed in (/dev/dri: the GPU, /dev/dvb: TV tuners, /dev/bus/usb: RTL-SDR sticks), so they work without
# group_add. Started with `user:` (not root), it runs the app as that user and changes nothing.
# It stops with a clear message when that user cannot write to /config: owning the folder is not always enough (the
# permission lists of a Synology NAS, a read-only or network folder).
set -eu

# Makes a file in /config, with the command in front that changes the user.
check_config() {
  if ! "$@" sh -c 'f="/config/.write-test-$$" && : > "$f" && rm -f "$f"' 2> /dev/null; then
    echo "StroopwafelCast: cannot start. User $PUID (group $PGID) cannot write to /config." >&2
    echo "StroopwafelCast: give this user read and write access to the folder that is /config, or set PUID and PGID to a user that has it." >&2
    exit 1
  fi
}

if [ "$(id -u)" != "0" ]; then
  PUID="$(id -u)"
  PGID="$(id -g)"
  check_config env
  exec "$@"
fi

PUID="${PUID:-1000}"
PGID="${PGID:-1000}"

mkdir -p /config
if [ "$(stat -c %u:%g /config)" != "$PUID:$PGID" ]; then
  if chown -R "$PUID:$PGID" /config; then
    echo "StroopwafelCast: /config now belongs to $PUID:$PGID"
  fi
fi

groups="$PGID"
# The group that the udev rules of rtl-sdr give a stick (Debian's and Ubuntu's number for it, which this image has too):
# also without a stick, so that one works that is connected, or gets its rules, after the start.
if [ -d /dev/bus/usb ]; then
  plugdev="$(getent group plugdev | cut -d: -f3)"
  [ -n "$plugdev" ] && [ "$plugdev" != "$PGID" ] && groups="$groups,$plugdev"
fi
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

check_config setpriv --reuid="$PUID" --regid="$PGID" --groups="$groups" --inh-caps=-all
exec setpriv --reuid="$PUID" --regid="$PGID" --groups="$groups" --inh-caps=-all "$@"
