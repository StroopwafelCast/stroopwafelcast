// Writes made-up teletext as an MPEG transport stream, for ffmpeg to mux into a simulated channel: page 888 with
// subtitles (ETSI EN 300 706 in the PES packets of EN 300 472). With `ordinary`, page 888 is an ordinary page instead,
// without the subtitle flag, as some channels have.

const HAM = [0x15, 0x02, 0x49, 0x5e, 0x64, 0x73, 0x38, 0x2f, 0xd0, 0xc7, 0x8c, 0x9b, 0xa1, 0xb6, 0xfd, 0xea]
const COLOURS = { red: 1, lime: 2, yellow: 3, blue: 4, magenta: 5, cyan: 6, white: 7 }
const PID = 0x100
const PMT_PID = 0x20

const reverse = (b) => {
  let r = 0
  for (let i = 0; i < 8; i++) r |= ((b >> i) & 1) << (7 - i)
  return r
}
const odd = (c) => {
  let ones = 0
  for (let i = 0; i < 7; i++) ones += (c >> i) & 1
  return ones % 2 ? c : c | 0x80
}

/** Magazine 8, a row: address, then 40 bytes. */
const packet = (row, bytes) => [HAM[(row & 1) << 3], HAM[row >> 1], ...bytes]
const header = (ordinary) =>
  packet(0, [
    ...[8, 8, 0, 8 /* erase */, 0, ordinary ? 0 : 8 /* subtitle */, 0, 0].map((d) => HAM[d]),
    ...Array(32).fill(odd(0x20)),
  ])
const line = (row, colour, text) =>
  packet(
    row,
    [0x0d, COLOURS[colour], 0x0b, 0x0b, ...Buffer.from(text, "latin1"), 0x0a, 0x0a]
      .concat(Array(40).fill(0x20))
      .slice(0, 40)
      .map(odd)
  )

function crc32(bytes) {
  let crc = 0xffffffff
  for (const b of bytes) {
    crc ^= b << 24
    for (let i = 0; i < 8; i++) crc = crc & 0x80000000 ? (crc << 1) ^ 0x04c11db7 : crc << 1
  }
  crc >>>= 0
  return [crc >>> 24, (crc >>> 16) & 255, (crc >>> 8) & 255, crc & 255]
}
function section(table, id, body) {
  const length = 5 + body.length + 4
  const s = [table, 0xb0 | (length >> 8), length & 255, id >> 8, id & 255, 0xc1, 0, 0, ...body]
  return [...s, ...crc32(s)]
}

/**
 * @param seconds length of the stream
 * @param cues [{ from, until, lines: [[colour, text], ...] }], in seconds
 */
export function teletext(seconds, cues, { ordinary = false } = {}) {
  const out = []
  const counters = new Map()
  const ts = (pid, start, payload) => {
    const cc = counters.get(pid) ?? 0
    counters.set(pid, (cc + 1) & 15)
    const stuffing = 184 - payload.length
    const head = [0x47, (start ? 0x40 : 0) | (pid >> 8), pid & 255, (stuffing ? 0x30 : 0x10) | cc]
    if (stuffing) head.push(stuffing - 1, ...(stuffing > 1 ? [0, ...Array(stuffing - 2).fill(0xff)] : []))
    out.push(Buffer.from([...head, ...payload]))
  }
  const table = (pid, s) => ts(pid, true, [0, ...s, ...Array(183 - s.length).fill(0xff)])
  const send = (at, packets) => {
    table(0, section(0, 1, [0, 1, 0xe0 | (PMT_PID >> 8), PMT_PID & 255]))
    const descriptor = [0x56, 5, ...Buffer.from("dut"), 0x09, 0x00]
    table(PMT_PID, section(2, 1, [0xff, 0xff, 0xf0, 0, 6, 0xe0 | (PID >> 8), PID & 255, 0xf0, descriptor.length, ...descriptor]))
    const data = [0x10, ...packets.flatMap((p) => [0x03, 0x2c, 0xe7, 0xe4, ...p.map(reverse)])]
    const pts = Math.round(at * 90000)
    const pes = [
      0, 0, 1, 0xbd, (data.length + 8) >> 8, (data.length + 8) & 255, 0x84, 0x80, 5,
      0x21 | ((pts >>> 29) & 0x0e), (pts >>> 22) & 255, 1 | ((pts >>> 14) & 0xfe), (pts >>> 7) & 255, 1 | ((pts << 1) & 0xfe),
      ...data,
    ]
    for (let i = 0; i < pes.length; i += 184) ts(PID, i === 0, pes.slice(i, i + 184))
  }

  // The page as it is now, five times a second: a channel's teletext never stops, and its times say how far it is.
  for (let i = 0; i < seconds * 5; i++) {
    const at = i / 5
    const rows = cues.find((c) => at >= c.from && at < c.until)?.lines ?? (ordinary ? [["white", "Een gewone pagina"]] : [])
    send(at, [header(ordinary), ...rows.map(([colour, text], r) => line(24 - 2 * (rows.length - r), colour, text))])
  }
  return Buffer.concat(out)
}
