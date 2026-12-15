// Writes a tiny PGS (Blu-ray) subtitle file for the walkthrough: one solid white box, shown from one time to another.
// ffmpeg can't make picture subtitles from text (tests/StroopwafelCast.Tests/Playback/PictureSubtitlesTests.cs has the same in C#).
//   node e2e/make-pgs.mjs out.sup <canvasW> <canvasH> <x> <y> <w> <h> <from s> <to s>
import { writeFileSync } from "node:fs"

const [out, cw, ch, x, y, w, h, from, to] = process.argv.slice(2)
const n = (v) => Number(v)
const u16 = (v) => [(v >> 8) & 0xff, v & 0xff]

const parts = []
const segment = (time, type, payload) => {
  const pts = Math.round(n(time) * 90_000)
  parts.push(
    Buffer.from([
      0x50,
      0x47, // "PG"
      (pts >>> 24) & 0xff,
      (pts >>> 16) & 0xff,
      (pts >>> 8) & 0xff,
      pts & 0xff,
      0,
      0,
      0,
      0,
      type,
      ...u16(payload.length),
    ]),
    Buffer.from(payload)
  )
}
const composition = (number, state, withObject) => [
  ...u16(n(cw)),
  ...u16(n(ch)),
  0x10,
  ...u16(number),
  state,
  0,
  0,
  withObject ? 1 : 0,
  ...(withObject ? [0, 0, 0, 0, ...u16(n(x)), ...u16(n(y))] : []),
]
const windowDef = [1, 0, ...u16(n(x)), ...u16(n(y)), ...u16(n(w)), ...u16(n(h))]
// Run-length coded lines of colour 1 (00 11LLLLLL LLLLLLLL CC), each ending in 00 00.
const line =
  n(w) < 64
    ? [0, 0x80 | n(w), 1, 0, 0]
    : [0, 0xc0 | (n(w) >> 8), n(w) & 0xff, 1, 0, 0]
const rle = Array.from({ length: n(h) }, () => line).flat()
const dataLength = rle.length + 4

segment(from, 0x16, composition(0, 0x80, true))
segment(from, 0x17, windowDef)
segment(from, 0x14, [0, 0, 1, 235, 128, 128, 255]) // palette entry 1: opaque white
segment(from, 0x15, [
  0,
  0,
  0,
  0xc0,
  (dataLength >> 16) & 0xff,
  (dataLength >> 8) & 0xff,
  dataLength & 0xff,
  ...u16(n(w)),
  ...u16(n(h)),
  ...rle,
])
segment(from, 0x80, [])
segment(to, 0x16, composition(1, 0x00, false))
segment(to, 0x17, windowDef)
segment(to, 0x80, [])
writeFileSync(out, Buffer.concat(parts))
