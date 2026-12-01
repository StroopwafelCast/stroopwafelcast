// A stand-in IPTV provider for the headless walkthrough (scripts/e2e.sh): an M3U playlist, a gzipped XMLTV guide
// with times around now, and live HLS made of ffmpeg segments. One server, two ports: CORS_PORT answers with
// Access-Control-Allow-Origin, NOCORS_PORT never does. StroopwafelCast plays everything through its proxy, so neither matters
// to it; the walkthrough checks that the browser never asks this server for anything.
//   HLS=/dir/with/seg000.ts… IMAGE=/logo.jpg CORS_PORT=5192 NOCORS_PORT=5193 node e2e/fake-iptv.mjs
// Channels:
//   Alpha    CORS
//   Bravo    no CORS
//   Charlie  a 302 without CORS headers to a CORS stream (like jmp2.uk links); like Pluto, its playlist is dated and 4 of
//            every 10 segments are an ad break's filler (pluto_tv_oando/clip/…adbumper…)
//   Delta    403 unless the user agent from its #EXTVLCOPT
//   Echo     a 20 s VOD slate (a channel with nothing on): loops
// /more.m3u: channels StroopwafelCast converts (TS=/dir with h264.ts, mpeg2.ts and hevc/seg000.ts…):
//   Foxtrot  raw MPEG-TS (H.264 progressive, MP2 sound) behind a link without .ts, like Xtream's; sent at its own pace
//            once through (60 s), then the connection ends, as live streams sometimes do
//   Golf     raw MPEG-TS, interlaced MPEG-2, behind a .ts link
//   Hotel    HLS whose master only has HEVC + AC-3
//   India    the same HEVC segments as a media playlist, with nothing that says what's in them
// Xtream Codes: player_api.php, xmltv.php and /live/{user}/{password}/{id}.m3u8 for the account e2e / secret (2
// connections): Kilo (News, in its guide), Lima and Mike (Sport); their streams are the live HLS.
// Radio: /radio.m3u lists Zulu FM (an Icecast-style MP3 stream with song titles every 8 KB) and Yankee (a PLS link
// to the same stream); RADIO=/file.mp3 is looped at 128 kbps.
// GET /_requests lists every request so far ({ port, path, ua }); ?reset=1 clears the list after answering.
import { existsSync, readdirSync, readFileSync } from "node:fs"
import { createServer } from "node:http"
import { join } from "node:path"
import { gzipSync } from "node:zlib"

const corsPort = Number(process.env.CORS_PORT ?? 5192)
const noCorsPort = Number(process.env.NOCORS_PORT ?? 5193)
const hls = process.env.HLS ?? ""
const image = process.env.IMAGE ? readFileSync(process.env.IMAGE) : null
const tsDir = process.env.TS ?? ""
const tsFile = (name) =>
  tsDir && existsSync(join(tsDir, name)) ? readFileSync(join(tsDir, name)) : null
const foxtrotTs = tsFile("h264.ts")
const golfTs = tsFile("mpeg2.ts")
const TS_SECONDS = 60
const hevcSegments =
  tsDir && existsSync(join(tsDir, "hevc"))
    ? readdirSync(join(tsDir, "hevc"))
        .filter((f) => /^seg\d+\.ts$/.test(f))
        .sort()
    : []
const radioMp3 =
  process.env.RADIO && existsSync(process.env.RADIO)
    ? readFileSync(process.env.RADIO)
    : null
const UA = "StroopwafelCastTest/1.0"
const SEGMENT = 2 // seconds
const WINDOW = 6 // segments in the live playlist
const t0 = Date.now()
let requests = []

const segments =
  hls && existsSync(hls)
    ? readdirSync(hls)
        .filter((f) => /^seg\d+\.ts$/.test(f))
        .sort()
    : []

const cors = `http://localhost:${corsPort}`
const noCors = `http://localhost:${noCorsPort}`
const playlist = () => `#EXTM3U url-tvg="${cors}/guide.xml.gz"
#EXTINF:-1 tvg-id="alpha.test" tvg-logo="${cors}/logo.jpg" group-title="Test",Alpha
${cors}/alpha/master.m3u8
#EXTINF:-1 tvg-id="bravo.test" tvg-logo="${cors}/logo.jpg" group-title="Test",Bravo
${noCors}/bravo/master.m3u8
#EXTINF:-1 tvg-id="charlie.test" group-title="Test",Charlie
${cors}/jump/charlie
#EXTINF:-1 tvg-id="delta.test" group-title="Other",Delta
#EXTVLCOPT:http-user-agent=${UA}
${cors}/delta/master.m3u8
#EXTINF:-1 tvg-id="echo.test" group-title="Other",Echo
${cors}/echo/master.m3u8
`

const stamp = (ms) =>
  new Date(ms).toISOString().replace(/[-:T]/g, "").slice(0, 14) + " +0000"
function guide() {
  const half = 30 * 60_000
  const start = Math.floor((Date.now() - 2 * 3_600_000) / half) * half
  const channels = ["alpha", "bravo", "charlie"]
  let xml = `<?xml version="1.0" encoding="UTF-8"?>\n<!DOCTYPE tv SYSTEM "xmltv.dtd">\n<tv>\n`
  for (const c of channels)
    xml += `  <channel id="${c}.test"><display-name>${c[0].toUpperCase()}${c.slice(1)}</display-name></channel>\n`
  for (const c of channels)
    for (let i = 0; i < 20; i++) {
      const name = `${c[0].toUpperCase()}${c.slice(1)}`
      xml +=
        `  <programme start="${stamp(start + i * half)}" stop="${stamp(start + (i + 1) * half)}" channel="${c}.test">` +
        `<title>${name} Show ${i + 1}</title><sub-title>Part ${i + 1}</sub-title>` +
        `<desc>The ${i + 1}th show on ${name}, all about testing.</desc><category>Test</category>` +
        `<episode-num system="onscreen">S1 E${i + 1}</episode-num>` +
        (c === "alpha" ? `<icon src="${cors}/logo.jpg?show=${i}"/>` : "") +
        `</programme>\n`
    }
  return gzipSync(xml + "</tv>\n")
}

const master = (media = "media.m3u8") =>
  `#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-STREAM-INF:BANDWIDTH=400000,RESOLUTION=320x180\n${media}\n`

const morePlaylist = () => `#EXTM3U
#EXTINF:-1 group-title="More",Foxtrot
${cors}/foxtrot/live
#EXTINF:-1 group-title="More",Golf
${cors}/golf/stream.ts
#EXTINF:-1 group-title="More",Hotel
${cors}/hotel/master.m3u8
#EXTINF:-1 group-title="More",India
${cors}/india/media.m3u8
`

const XTREAM = { user: "e2e", password: "secret" }
const xtreamCategories = [
  { category_id: "1", category_name: "News", parent_id: 0 },
  { category_id: "2", category_name: "Sport", parent_id: 0 },
]
const xtreamStreams = [
  [501, "Kilo", "1", "kilo.test"],
  [502, "Lima", "2", null],
  [503, "Mike", "2", null],
].map(([id, name, category, epg], i) => ({
  num: String(i + 21),
  name,
  stream_type: "live",
  stream_id: id,
  stream_icon: "",
  epg_channel_id: epg,
  category_id: category,
  tv_archive: 0,
}))

/** The panel's JSON API: the account (with a login), its categories and live streams. */
function xtreamApi(url) {
  const q = url.searchParams
  if (q.get("username") !== XTREAM.user || q.get("password") !== XTREAM.password)
    return { user_info: { auth: 0 } }
  if (q.get("action") === "get_live_categories") return xtreamCategories
  if (q.get("action") === "get_live_streams") return xtreamStreams
  return {
    user_info: {
      username: XTREAM.user,
      auth: 1,
      status: "Active",
      exp_date: String(Math.floor(Date.now() / 1000) + 90 * 86400),
      active_cons: "0",
      max_connections: "2",
      allowed_output_formats: ["m3u8", "ts"],
    },
    server_info: { url: "localhost", port: String(corsPort), timezone: "UTC" },
  }
}

/** The account's guide: Kilo's programmes around now. */
function xtreamGuide() {
  const hour = 3_600_000
  const start = Math.floor(Date.now() / hour) * hour - hour
  let xml = `<?xml version="1.0" encoding="UTF-8"?>\n<tv>\n  <channel id="kilo.test"><display-name>Kilo</display-name></channel>\n`
  for (let i = 0; i < 6; i++)
    xml += `  <programme start="${stamp(start + i * hour)}" stop="${stamp(start + (i + 1) * hour)}" channel="kilo.test"><title>Kilo News ${i + 1}</title></programme>\n`
  return xml + "</tv>\n"
}

/** Raw MPEG-TS at its own pace (from a one-second head start), once through, then the connection ends. */
function rawTs(req, res, data, type) {
  res.writeHead(200, { "Content-Type": type, "Cache-Control": "no-store" })
  const rate = data.length / TS_SECONDS
  const start = Date.now()
  let sent = 0
  const tick = () => {
    const due = Math.min(
      data.length,
      Math.floor(((Date.now() - start) / 1000 + 1) * rate)
    )
    while (sent < due) {
      const n = Math.min(65536, due - sent)
      res.write(data.subarray(sent, sent + n))
      sent += n
    }
    if (sent >= data.length) {
      clearInterval(timer)
      res.end()
    }
  }
  const timer = setInterval(tick, 50)
  tick()
  req.on("close", () => clearInterval(timer))
}

/** Segment i of the live window is an ad break's filler (Charlie): 4 of every 10. */
const isAd = (i) => i % 10 >= 6

/**
 * A live window over the segments, moving with the clock and looping (a discontinuity at each wrap). With `pluto`,
 * dated (one EXT-X-PROGRAM-DATE-TIME at the top, as Pluto does) and with ad-break filler segments.
 */
function live(pluto = false, list = segments) {
  const n = list.length
  const now = Math.floor((Date.now() - t0) / 1000 / SEGMENT) + WINDOW
  const first = now - WINDOW + 1
  let text = `#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:${SEGMENT}\n#EXT-X-MEDIA-SEQUENCE:${first}\n`
  text += `#EXT-X-DISCONTINUITY-SEQUENCE:${Math.floor(first / n)}\n`
  if (pluto)
    text += `#EXT-X-PROGRAM-DATE-TIME:${new Date(t0 + (first - WINDOW) * SEGMENT * 1000).toISOString()}\n`
  for (let i = first; i <= now; i++) {
    if (i % n === 0 && i !== first) text += "#EXT-X-DISCONTINUITY\n"
    const name = list[i % n]
    const uri =
      pluto && isAd(i)
        ? `pluto_tv_oando/clip/ptv-adbumperanimationdots/${name}`
        : name
    text += `#EXTINF:${SEGMENT}.000,\n${uri}\n`
  }
  return text
}

/** The first 10 segments as a finished VOD (20 s). */
function slate() {
  let text = `#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:${SEGMENT}\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-MEDIA-SEQUENCE:0\n`
  for (const s of segments.slice(0, 10))
    text += `#EXTINF:${SEGMENT}.000,\n${s}\n`
  return text + "#EXT-X-ENDLIST\n"
}

const radioPlaylist = () => `#EXTM3U
#EXTINF:-1 tvg-logo="${cors}/logo.jpg" group-title="Pop",Zulu FM
${cors}/zulu.mp3
#EXTINF:-1 group-title="Talk",Yankee
${cors}/yankee.pls
`

/** "Zulu Artist 3 - Song 3" every four titles (one per 8 KB, about two a second). */
export const radioTitle = (n) => `Zulu Artist ${Math.floor(n / 4)} - Song ${Math.floor(n / 4)}`

/** An Icecast stream: the MP3 looped at 128 kbps (2 s burst first), with titles when asked (Icy-MetaData: 1). */
function icecast(req, res) {
  const meta = req.headers["icy-metadata"] === "1"
  const metaInt = 8192
  res.writeHead(200, {
    "Content-Type": "audio/mpeg",
    "icy-name": "Zulu FM",
    ...(meta ? { "icy-metaint": String(metaInt) } : {}),
  })
  const rate = 16000
  let position = 0
  let untilMeta = metaInt
  let titles = 0
  let sent = 0
  const start = Date.now()
  const tick = () => {
    const due = rate * 2 + ((Date.now() - start) / 1000) * rate
    while (sent < due) {
      let chunk = Math.min(4096, due - sent, radioMp3.length - position)
      if (meta) chunk = Math.min(chunk, untilMeta)
      chunk = Math.max(1, Math.floor(chunk))
      res.write(radioMp3.subarray(position, position + chunk))
      sent += chunk
      position = (position + chunk) % radioMp3.length
      if (!meta) continue
      untilMeta -= chunk
      if (untilMeta > 0) continue
      const text = Buffer.from(`StreamTitle='${radioTitle(titles++)}';`)
      const blocks = Math.ceil(text.length / 16)
      const block = Buffer.alloc(1 + blocks * 16)
      block[0] = blocks
      text.copy(block, 1)
      res.write(block)
      untilMeta = metaInt
    }
  }
  tick()
  const timer = setInterval(tick, 100)
  req.on("close", () => clearInterval(timer))
}

function handler(withCors, port) {
  return (req, res) => {
    const url = new URL(req.url, "http://localhost")
    if (url.pathname === "/_requests") {
      res.writeHead(200, { "Content-Type": "application/json" })
      res.end(JSON.stringify(requests))
      if (url.searchParams.has("reset")) requests = []
      return
    }
    requests.push({ port, path: url.pathname, ua: req.headers["user-agent"] })
    const send = (status, type, body, extra = {}) => {
      res.writeHead(status, {
        "Content-Type": type,
        "Cache-Control": "no-store",
        ...(withCors && !extra.noCors
          ? { "Access-Control-Allow-Origin": "*" }
          : {}),
        ...(extra.headers ?? {}),
      })
      res.end(body)
    }
    const path = url.pathname
    if (req.method === "OPTIONS") return send(204, "text/plain", "")
    if (path === "/playlist.m3u")
      return send(200, "audio/x-mpegurl", playlist())
    if (path === "/more.m3u")
      return send(200, "audio/x-mpegurl", morePlaylist())
    if (path === "/player_api.php")
      return send(200, "application/json", JSON.stringify(xtreamApi(url)))
    if (path === "/xmltv.php")
      return url.searchParams.get("password") === XTREAM.password
        ? send(200, "application/xml", xtreamGuide())
        : send(403, "text/plain", "no")
    const xtream = new RegExp(
      `^/live/${XTREAM.user}/${XTREAM.password}/(\\d+\\.m3u8|seg\\d+\\.ts)$`
    ).exec(path)
    if (xtream && /\.m3u8$/.test(xtream[1]))
      return send(200, "application/vnd.apple.mpegurl", live())
    if (xtream && segments.includes(xtream[1]))
      return send(200, "video/mp2t", readFileSync(join(hls, xtream[1])))
    if (path === "/foxtrot/live" && foxtrotTs)
      return rawTs(req, res, foxtrotTs, "application/octet-stream")
    if (path === "/golf/stream.ts" && golfTs)
      return rawTs(req, res, golfTs, "video/mp2t")
    if (path === "/hotel/master.m3u8")
      return send(
        200,
        "application/vnd.apple.mpegurl",
        `#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=320x180,CODECS="hvc1.1.6.L60.90,ac-3"\nmedia.m3u8\n`
      )
    if (/^\/(hotel|india)\/media\.m3u8$/.test(path))
      return send(
        200,
        "application/vnd.apple.mpegurl",
        live(false, hevcSegments)
      )
    const hevc = /^\/(hotel|india)\/(seg\d+\.ts)$/.exec(path)
    if (hevc && hevcSegments.includes(hevc[2]))
      return send(200, "video/mp2t", readFileSync(join(tsDir, "hevc", hevc[2])))
    if (path === "/guide.xml.gz") return send(200, "application/gzip", guide())
    if (path === "/radio.m3u")
      return send(200, "audio/x-mpegurl", radioPlaylist())
    if (path === "/yankee.pls")
      return send(
        200,
        "audio/x-scpls",
        `[playlist]\nFile1=${cors}/zulu.mp3\nTitle1=Yankee\nNumberOfEntries=1\n`
      )
    if (path === "/zulu.mp3")
      return radioMp3 ? icecast(req, res) : send(404, "text/plain", "no radio")
    if (path === "/logo.jpg")
      return image
        ? send(200, "image/jpeg", image)
        : send(404, "text/plain", "no logo")
    // Like jmp2.uk: the redirect itself carries no CORS headers.
    if (path === "/jump/charlie")
      return send(302, "text/plain", "", {
        noCors: true,
        headers: { Location: `${cors}/charlie/master.m3u8` },
      })

    const m = /^\/(alpha|bravo|charlie|delta|echo)\/(.+)$/.exec(path)
    if (!m) return send(404, "text/plain", "not found")
    const [, channel, file] = m
    if (channel === "delta" && req.headers["user-agent"] !== UA)
      return send(403, "text/plain", "wrong player")
    if (file === "master.m3u8")
      return send(200, "application/vnd.apple.mpegurl", master())
    if (file === "media.m3u8")
      return send(
        200,
        "application/vnd.apple.mpegurl",
        channel === "echo" ? slate() : live(channel === "charlie")
      )
    const segment = file.split("/").pop()
    if (/^seg\d+\.ts$/.test(segment) && segments.includes(segment))
      return send(200, "video/mp2t", readFileSync(join(hls, segment)))
    return send(404, "text/plain", "not found")
  }
}

createServer(handler(true, corsPort)).listen(corsPort, () =>
  console.log(`fake IPTV (CORS) on ${corsPort}, ${segments.length} segments`)
)
createServer(handler(false, noCorsPort)).listen(noCorsPort, () =>
  console.log(`fake IPTV (no CORS) on ${noCorsPort}`)
)
