#!/usr/bin/env bash
# Puts the Synology package together. Runs in synology/Dockerfile only, where /spk/target/app has the app.
#   Usage: pack.sh <version> <build> <output folder>
set -euo pipefail
VERSION="$1" BUILD="$2" OUT="$3"
SRC=/src SPK=/spk TARGET=/spk/target
PROGRAMS="$TARGET/app/third-party-programs"

# DSM accepts only numbers in a version: 0.1.0-dev.5 is 0.1.0-<build>.
PACKAGE_VERSION="${VERSION%%-*}-$BUILD"

cp -a /usr/lib/jellyfin-ffmpeg "$TARGET/ffmpeg"

# Jellyfin's libva finds the graphics drivers only in fixed folders in /usr/lib, and reads no LIBVA_DRIVERS_PATH. A
# package cannot write there, so its copy gets the package's folder (shorter, filled up with zeros).
perl -0777 -pi -e '
  $old = "/usr/lib/jellyfin-ffmpeg/lib/dri:/usr/lib/x86_64-linux-gnu/dri:/usr/lib/dri:/usr/local/lib/dri\0";
  $new = "/var/packages/stroopwafelcast/target/ffmpeg/lib/dri";
  $new .= "\0" x (length($old) - length($new));
  s/\Q$old\E/$new/g == 1 or die "libva has other driver folders than expected\n";
' "$(realpath "$TARGET/ffmpeg/lib/libva.so.2")"

# Every library that .NET and ffmpeg need and DSM may not have, with its copyright file. Not glibc's own: those must be
# DSM's. .NET loads ICU and OpenSSL by name, so ldd does not see them.
mkdir -p "$TARGET/lib"
lib=/usr/lib/x86_64-linux-gnu
{
  find "$TARGET/ffmpeg" "$TARGET/app" -type f \( -name '*.so*' -o -perm -u+x \) ! -name 'libcoreclrtraceptprovider.so'
  ls "$lib"/libicu{uc,i18n,data}.so.72 "$lib"/lib{ssl,crypto}.so.3
} > /tmp/roots
rm -f "$TARGET/app/libcoreclrtraceptprovider.so" # LTTng tracing, which needs a library that nothing else needs
{
  ls "$lib"/libicu{uc,i18n,data}.so.72 "$lib"/lib{ssl,crypto}.so.3
  while read -r file; do
    { LD_LIBRARY_PATH="$TARGET/ffmpeg/lib" ldd "$file" 2> /dev/null || true; } | tee -a /tmp/ldd | awk '$2 == "=>" && $3 ~ /^\// { print $3 }'
  done < /tmp/roots
} | sort -u > /tmp/libraries
if grep "not found" /tmp/ldd | sort -u | grep .; then echo "Libraries are missing" >&2; exit 1; fi
while read -r file; do
  [[ "$file" == "$TARGET"/* || "$file" == /usr/lib/jellyfin-ffmpeg/* ]] && continue
  real="$(realpath "$file")"
  package="$({ dpkg -S "$real" || dpkg -S "${real#/usr}"; } 2> /dev/null | head -1 | cut -d: -f1)"
  [[ -n "$package" ]] || { echo "No package has $file" >&2; exit 1; }
  [[ "$package" == libc6 ]] && continue
  cp -L "$file" "$TARGET/lib/$(basename "$file")"
  mkdir -p "$PROGRAMS/$package"
  cp -L "/usr/share/doc/$package/copyright" "$PROGRAMS/$package/copyright"
done < /tmp/libraries
cp -rL /usr/share/common-licenses "$PROGRAMS/common-licenses"
cp /var/lib/dpkg/status "$PROGRAMS/dpkg-status"

# DSM's menu: the shortcut, its icons, and the ports for the firewall.
mkdir -p "$TARGET/ui/images"
cp "$SRC/app/config" "$SRC/app/stroopwafelcast.sc" "$TARGET/ui/"
icon() { /usr/lib/jellyfin-ffmpeg/ffmpeg -v error -y -i "$SRC/icon.png" -vf "scale=$1:$1:flags=lanczos" "$2"; }
for size in 16 24 32 48 64 72 256; do icon "$size" "$TARGET/ui/images/stroopwafelcast-$size.png"; done

cd "$SPK"
cp "$TARGET/ui/images/stroopwafelcast-64.png" PACKAGE_ICON.PNG
cp "$TARGET/ui/images/stroopwafelcast-256.png" PACKAGE_ICON_256.PNG
cp -r "$SRC/conf" "$SRC/scripts" "$SRC/WIZARD_UIFILES" "$SRC/LICENSE" .
cp WIZARD_UIFILES/install_uifile.sh WIZARD_UIFILES/upgrade_uifile.sh
chmod 755 scripts/* WIZARD_UIFILES/*.sh
chmod -R u+rwX,go+rX,go-w target
tar -C target --owner=0 --group=0 --numeric-owner -czf package.tgz .
sed -e "s/@VERSION@/$PACKAGE_VERSION/" -e "s/@CHECKSUM@/$(md5sum package.tgz | cut -d' ' -f1)/" \
  -e "s/@SIZE@/$(du -sk target | cut -f1)/" "$SRC/INFO" > INFO
mkdir -p "$OUT"
tar --owner=0 --group=0 --numeric-owner -cf "$OUT/StroopwafelCast-$VERSION-synology-x86_64.spk" \
  INFO package.tgz scripts conf WIZARD_UIFILES LICENSE PACKAGE_ICON.PNG PACKAGE_ICON_256.PNG
ls -lh "$OUT"
