#!/usr/bin/env bash
# Unpacks welle-cli (welle.io's command-line DAB+ decoder) and the three libraries it needs (libairspy, libfaad,
# libsoapysdr) from Ubuntu's packages into .tools/welle, without root and without the welle.io GUI's Qt.
# StroopwafelCast runs it with LD_LIBRARY_PATH=.tools/welle/lib. librtlsdr comes from the system (apt install rtl-sdr).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/.tools/welle"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
cd "$WORK"
apt-get download welle.io libairspy0 libfaad2 libsoapysdr0.8 >/dev/null
mkdir -p root
for deb in *.deb; do dpkg -x "$deb" root; done
rm -rf "$OUT"
mkdir -p "$OUT/lib"
cp root/usr/bin/welle-cli "$OUT/"
cp -P root/usr/lib/x86_64-linux-gnu/libairspy.so* root/usr/lib/x86_64-linux-gnu/libfaad.so* \
      root/usr/lib/x86_64-linux-gnu/libSoapySDR.so* "$OUT/lib/"
if LD_LIBRARY_PATH="$OUT/lib" ldd "$OUT/welle-cli" | grep -q "not found"; then
  echo "welle-cli still misses libraries:" >&2
  LD_LIBRARY_PATH="$OUT/lib" ldd "$OUT/welle-cli" | grep "not found" >&2
  exit 1
fi
echo "welle-cli in $OUT ($(LD_LIBRARY_PATH="$OUT/lib" "$OUT/welle-cli" -h 2>&1 | head -1))"
