// The website's screenshots, from the demo library scripts/screenshots.sh makes (run that, not this): sets a fresh
// server up (account, libraries, some history), photographs Home, the films, a film, the player, a show, music, a phone,
// the TV layout, and Skip intro and Up next, in the dark theme, and only then adds made-up TV channels and radio
// stations for the TV guide, a live channel and the radio.
import { mkdirSync, readFileSync, writeFileSync } from "node:fs"
import { chromium, devices } from "playwright"

const { BASE, OUT, MEDIA, FILES, FILES_URL, RADIO } = process.env
const USER = "alex"
const PASSWORD = "demo-password"
const H = { "X-StroopwafelCast-Request": "1" }
const log = (msg) => console.log(`[shots] ${msg}`)

const browser = await chromium.launch({
  args: ["--disable-features=HardwareMediaKeyHandling", "--autoplay-policy=no-user-gesture-required"],
})
const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2, colorScheme: "dark" })
const page = await ctx.newPage()
const api = ctx.request

async function call(method, path, data) {
  const res = await api.fetch(BASE + path, { method, data, headers: H })
  if (!res.ok()) throw new Error(`${method} ${path}: ${res.status()} ${await res.text()}`)
  const text = await res.text()
  return text ? JSON.parse(text) : null
}
const get = (path) => call("GET", path)

// ---- Made-up channels and stations: logos (drawn here), playlists and a guide around now -------------------------

const channels = [
  ["cinema-classics", "Cinema Classics", "Films", "#7f1d1d", ["Metropolis", "The General", "Nosferatu", "His Girl Friday", "Charade", "Detour"]],
  ["animation-one", "Animation One", "Kids", "#0f766e", ["Big Buck Bunny", "Caminandes", "Sintel", "Spring", "Sprite Fright", "Coffee Run"]],
  ["nature-world", "Nature World", "Documentary", "#166534", ["Wild Alps", "Life on the Reef", "The Great Migration", "Forests of the North", "Desert Nights"]],
  ["news-24", "News 24", "News", "#1e3a8a", ["News", "Weather", "The World Today", "Business Update"]],
  ["sport-live", "Sport Live", "Sport", "#9a3412", ["Cycling: Stage 12", "Football Tonight", "Tennis Highlights", "Sailing World Cup"]],
  ["music-hits", "Music Hits", "Music", "#86198f", ["Top 40", "Classic Hits", "Live in Concert", "Jazz at Night"]],
  ["docu", "Docu", "Documentary", "#44403c", ["Inside the Machine", "Cities from Above", "The Story of Bread", "Engineering Giants"]],
  ["retro-tv", "Retro TV", "Entertainment", "#a16207", ["Bonanza", "Flash Gordon", "Sherlock Holmes", "One Step Beyond", "The Lucy Show"]],
  ["science-now", "Science Now", "Documentary", "#155e75", ["Space Frontiers", "The Quantum World", "Robots Among Us", "Deep Ocean"]],
  ["comedy-club", "Comedy Club", "Entertainment", "#be185d", ["Stand-up Night", "The Beverly Hillbillies", "Improv Hour", "Sketch Show"]],
  ["kids-club", "Kids Club", "Kids", "#4d7c0f", ["Cartoon Time", "Caminandes", "Story Hour", "Puppet Theatre", "Big Buck Bunny"]],
  ["history", "History", "Documentary", "#7c2d12", ["The Silent Era", "Castles of Europe", "Ancient Rome", "The Space Race"]],
  ["travel", "Travel", "Lifestyle", "#0369a1", ["Island Hopping", "Rail Journeys", "City Breaks", "Mountain Roads"]],
  ["cooking", "Cooking", "Lifestyle", "#c2410c", ["Bake Off at Home", "Street Food", "The Stroopwafel Story", "Weeknight Dinners"]],
  ["weather", "Weather", "News", "#0284c7", ["Weather", "The Week Ahead", "Weather", "Storm Watch"]],
  ["arts", "Arts", "Entertainment", "#6d28d9", ["Opera Night", "Gallery Tour", "Ballet", "Film Club"]],
]
// The simulated stick's stations (scripts/screenshots.sh); their pictures are drawn here, before the scan.
const stations = JSON.parse(readFileSync(`${RADIO}/radio.json`, "utf8")).dab.flatMap((d) => d.services)

async function drawLogos() {
  mkdirSync(`${FILES}/logos`, { recursive: true })
  const p = await browser.newPage({ deviceScaleFactor: 1 })
  const logos = [
    ...channels.map(([id, name, , colour]) => [`${FILES}/logos/${id}.png`, name, colour]),
    ...stations.map((s) => [`${RADIO}/${s.slide}`, s.label, s.colour]),
  ]
  for (const [path, name, colour] of logos) {
    await p.setContent(
      `<style>body{margin:0}#l{width:400px;height:400px;display:flex;align-items:center;justify-content:center;
       background:${colour};border-radius:72px;font:800 68px/1.05 system-ui,sans-serif;color:#fff;text-align:center;
       letter-spacing:-1px;padding:40px;box-sizing:border-box}</style><div id="l">${name}</div>`,
    )
    await p.locator("#l").screenshot({ path, omitBackground: true })
  }
  await p.close()
}

function writeLists() {
  const m3u = ["#EXTM3U"]
  channels.forEach(([id, name, group], i) => {
    m3u.push(`#EXTINF:-1 tvg-id="${id}" tvg-chno="${i + 1}" tvg-logo="${FILES_URL}/logos/${id}.png" group-title="${group}",${name}`)
    m3u.push(`${FILES_URL}/live/${id}.m3u8`)
  })
  writeFileSync(`${FILES}/channels.m3u`, m3u.join("\n") + "\n")

  // Programmes from 3 hours ago to a day ahead, 30, 60 or 90 minutes each, starting on the half hour.
  const stamp = (d) => d.toISOString().replace(/[-:T]/g, "").slice(0, 14) + " +0000"
  const start = new Date(Math.floor(Date.now() / 1800000) * 1800000 - 3 * 3600000)
  const xml = ['<?xml version="1.0" encoding="UTF-8"?>', "<tv>"]
  for (const [id, name] of channels) xml.push(`<channel id="${id}"><display-name>${name}</display-name></channel>`)
  channels.forEach(([id, , group, , titles], c) => {
    let t = new Date(start)
    for (let i = 0; t.getTime() < start.getTime() + 27 * 3600000; i++) {
      const minutes = [30, 60, 90, 60, 30][(i + c) % 5]
      const end = new Date(t.getTime() + minutes * 60000)
      // What the live channel shows (scripts/screenshots.sh).
      const now = t.getTime() <= Date.now() && end.getTime() > Date.now()
      const title = id === "science-now" && now ? "Launch to the Moon" : titles[(i + c) % titles.length]
      xml.push(
        `<programme start="${stamp(t)}" stop="${stamp(end)}" channel="${id}"><title>${title.replace(/&/g, "&amp;")}</title>` +
          `<desc>${group}: ${title.replace(/&/g, "&amp;")}.</desc></programme>`,
      )
      t = end
    }
  })
  xml.push("</tv>")
  writeFileSync(`${FILES}/guide.xml`, xml.join("\n") + "\n")
}

// ---- Setting up -----------------------------------------------------------------------------------------------------

async function waitFor(what, check, seconds = 300) {
  for (let i = 0; i < seconds; i++) {
    const done = await check()
    if (done) return done
    await new Promise((r) => setTimeout(r, 1000))
  }
  throw new Error(`Timed out waiting for ${what}`)
}

async function setUp() {
  await call("POST", "/api/setup", { username: USER, password: PASSWORD })
  await call("POST", "/api/auth/login", { username: USER, password: PASSWORD, rememberMe: true })
  await call("PUT", "/api/auth/me", { displayName: "Alex" })
  log("account")

  const library = (name, type, folder) =>
    call("POST", "/api/libraries", {
      name, type, paths: [`${MEDIA}/${folder}`], metadataLanguage: "en-US", seekPreviews: false, findIntros: false,
    })
  await library("Movies", "Movies", "Films")
  await library("TV shows", "Shows", "Series")
  await library("Music", "Music", "Music")
  await new Promise((r) => setTimeout(r, 3000))
  await waitFor("the scans", async () => (await get("/api/scans")).scans.length === 0, 900)
  log("scanned")
}

// Live TV and radio come last: everything but the guide is photographed without them, as on a server that has none
// (Home's On now row would make it look like a TV service).
async function addLiveTv() {
  await drawLogos()
  writeLists()
  await call("POST", "/api/livetv/playlists", {
    name: "Demo TV", location: `${FILES}/channels.m3u`, userAgent: null, referrer: null, refreshHours: null, purpose: "Tv",
  })
  await call("POST", "/api/livetv/guides", { name: "Demo guide", location: `${FILES}/guide.xml`, refreshHours: null, sortOrder: null })
  const tuner = await call("POST", "/api/radio/tuners", { name: "RTL-SDR", deviceKey: "sim:radio", fm: true, dab: true })
  await waitFor("the guide", async () => (await get("/api/livetv/sources")).guides.some((g) => g.programmeCount > 0), 120)
  const live = await get("/api/livetv/channels")
  for (const name of ["Cinema Classics", "Nature World"]) {
    const ch = live.find((c) => c.name === name)
    if (ch) await call("PUT", `/api/livetv/channels/${ch.id}/favorite`, { favorite: true })
  }
  // The logos come at the end of the scan; then every station it found is added.
  const scan = `/api/radio/tuners/${tuner.id}/scan`
  await waitFor("the radio scan", async () => !(await get(scan)).scanning, 300)
  await call("POST", `${scan}/add`, { stations: (await get(scan)).stations.map((s) => s.key) })
  await waitFor("the logos", async () => (await get("/api/radio/stations")).filter((s) => s.logo).length >= stations.length, 30)
    .catch((e) => log(`${e.message} (going on)`))
  log("live TV and radio")
}

async function libraries() {
  const all = await get("/api/libraries")
  return Object.fromEntries(all.map((l) => [l.name, l.id]))
}

async function item(libraryId, title, kind) {
  const list = await get(`/api/items?libraryId=${libraryId}${kind ? `&kind=${kind}` : ""}`)
  const found = list.find((i) => i.title === title)
  if (!found) throw new Error(`No "${title}" in ${libraryId}: ${list.map((i) => i.title).join(", ")}`)
  return found
}

// A show's episodes, through its seasons (the library's episode list doesn't say which show an episode is from).
async function episodes(libs, show) {
  const seasons = await get(`/api/items?parentId=${(await item(libs["TV shows"], show)).id}`)
  return (await Promise.all(seasons.map((s) => get(`/api/items?parentId=${s.id}`)))).flat()
}

async function history(libs) {
  const minutes = (m) => m * 60 * 10_000_000
  const progress = async (title, m) =>
    call("POST", "/api/playback/progress", { itemId: (await item(libs.Movies, title)).id, positionTicks: minutes(m), ended: false })
  await progress("Night of the Living Dead", 41)
  await progress("Metropolis", 63)
  await progress("Sintel", 6)
  await progress("Tears of Steel", 4)
  for (const title of ["Tears of Steel", "Big Buck Bunny", "The General"])
    await call("PUT", `/api/items/${(await item(libs.Movies, title)).id}/user-data`, { isFavorite: true })
  const played = async (show, season, upTo) => {
    const list = (await episodes(libs, show)).filter((e) => e.seasonNumber === season && e.episodeNumber <= upTo)
    if (list.length !== upTo) throw new Error(`${show}: ${list.length} of season ${season}'s first ${upTo} episodes`)
    return list
  }
  for (const e of [...await played("Bonanza", 1, 4), ...await played("Sherlock Holmes", 1, 2), ...await played("Flash Gordon", 1, 1)])
    await call("PUT", `/api/items/${e.id}/user-data`, { played: true })
  log("history")
}

// Artists' pictures and album covers are looked up in the background after the scan; the shot needs The Slip's.
async function waitForMusicInfo(libs) {
  await waitFor("The Slip's cover", async () => {
    const albums = await get(`/api/music/${libs.Music}/albums`)
    const artists = await get(`/api/music/${libs.Music}/artists`)
    return albums.find((a) => a.title === "The Slip")?.cover && artists.find((a) => a.name === "Nine Inch Nails")?.image
  }, 240).catch((e) => log(`${e.message} (going on)`))
}

// What a scan starts in the background (artwork, music info) shows as a spinner in the top bar until it's done.
async function waitForTasks() {
  await waitFor("background tasks", async () =>
    (await get("/api/system/tasks")).every((t) => t.state !== "Running" && t.state !== "Queued"), 300,
  ).catch((e) => log(`${e.message} (going on)`))
}

// ---- Photographing --------------------------------------------------------------------------------------------------

async function settle(p) {
  await p.waitForLoadState("networkidle").catch(() => {})
  await p.evaluate(async () => {
    await document.fonts.ready
    const imgs = [...document.images].filter((i) => i.getBoundingClientRect().top < innerHeight)
    const loaded = Promise.all(imgs.map((i) => (i.complete ? null : new Promise((r) => { i.onload = i.onerror = r }))))
    await Promise.race([loaded, new Promise((r) => setTimeout(r, 10_000))])
  })
  await p.waitForTimeout(800)
}

async function shot(p, name, path) {
  if (path) await p.goto(BASE + path, { waitUntil: "domcontentloaded" })
  await settle(p)
  // Out of the way, on a computer (on a touch screen, a mouse would bring the rows' arrows out).
  if (!(await p.evaluate(() => matchMedia("(pointer: coarse)").matches))) await p.mouse.move(0, 0)
  await p.screenshot({ path: `${OUT}/${name}.jpg`, type: "jpeg", quality: 88 })
  log(name)
}

// Skip intro and Up next on Bonanza S02E03, the real episode, by its chapters (scripts/screenshots.sh): the title card
// from 1:48 to 1:51, the four Cartwrights from 48:04. A window of its own, after Home's shots (it ends played).
async function episode(state, libs) {
  const ep = (await episodes(libs, "Bonanza")).find((e) => e.seasonNumber === 2 && e.episodeNumber === 3)
  if (!ep) throw new Error("No Bonanza S02E03")
  const c = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2, colorScheme: "dark", storageState: state })
  const p = await c.newPage()
  const at = async (from, until, testId) => {
    await p.goto(`${BASE}/play/${ep.id}?t=${from}`, { waitUntil: "domcontentloaded" })
    await p.getByTestId(testId).waitFor({ timeout: 60_000 })
    await p.waitForFunction((u) => (document.querySelector("video")?.currentTime ?? 0) > u, until, { timeout: 60_000 })
    await p.screenshot({ path: `${OUT}/${testId}.jpg`, type: "jpeg", quality: 88 })
    log(testId)
  }
  await at(105, 109.3, "skip-intro")
  await at(2880, 2884.8, "up-next")
  await c.close()
}

async function player(tos) {
  await page.goto(`${BASE}/play/${tos}?t=29`, { waitUntil: "domcontentloaded" })
  const video = page.locator("video").first()
  await video.waitFor({ timeout: 60_000 })
  await page.waitForFunction(() => (document.querySelector("video")?.currentTime ?? 0) > 29.5, null, { timeout: 60_000 })
  await page.keyboard.press("c")
  await page.waitForFunction(() => (document.querySelector("video")?.currentTime ?? 0) > 31.6, null, { timeout: 30_000 })
  await page.keyboard.press("k")
  await page.mouse.move(720, 500)
  await page.mouse.move(740, 520)
  await page.waitForTimeout(700)
  await page.screenshot({ path: `${OUT}/player.jpg`, type: "jpeg", quality: 88 })
  log("player")
}

// A live channel, with the list of channels over the picture.
async function liveChannel(p) {
  const channel = (await get("/api/livetv/channels")).find((c) => c.name === "Science Now")
  await p.goto(`${BASE}/live/${channel.id}`, { waitUntil: "domcontentloaded" })
  await p.waitForFunction(() => (document.querySelector("video")?.currentTime ?? 0) > 3, null, { timeout: 60_000 })
  await p.keyboard.press("g")
  await p.getByTestId("mini-guide").waitFor()
  await settle(p)
  await p.mouse.move(400, 400)
  await p.mouse.move(420, 420)
  await p.waitForTimeout(500)
  await p.screenshot({ path: `${OUT}/live.jpg`, type: "jpeg", quality: 88 })
  log("live")
}

// The stations, with one playing.
async function radio(p) {
  await p.goto(`${BASE}/radio`, { waitUntil: "domcontentloaded" })
  await p.getByTestId("radio-station").filter({ hasText: "Jazz Lounge" }).click()
  await p.waitForFunction(() => [...document.querySelectorAll("audio")].some((a) => a.currentTime > 3), null, { timeout: 60_000 })
  await shot(p, "radio")
}

mkdirSync(OUT, { recursive: true })
await setUp()
const libs = await libraries()
await history(libs)
await waitForMusicInfo(libs)
await waitForTasks()

await shot(page, "home", "/")
await shot(page, "films", `/libraries/${libs.Movies}`)
const sintel = await item(libs.Movies, "Sintel")
const tos = await item(libs.Movies, "Tears of Steel")
await shot(page, "film", `/items/${tos.id}`)
await player(tos.id)
await shot(page, "series", `/items/${(await item(libs["TV shows"], "Bonanza")).id}`)
// The other windows start from this sign-in, before music plays (a queue would bring the player bar along).
const state = await ctx.storageState()

// An album with a song playing, for the player bar.
const slip = (await get(`/api/music/${libs.Music}/albums`)).find((a) => a.title === "The Slip")
await page.goto(`${BASE}/music/albums/${slip.id}`, { waitUntil: "domcontentloaded" })
await page.getByText("Letting You", { exact: true }).click()
await page.waitForFunction(() => [...document.querySelectorAll("audio")].some((a) => a.currentTime > 3), null, { timeout: 30_000 })
await shot(page, "album")

// A phone: Chromium in the iPhone's size (WebKit needs system libraries this computer may not have).
const iphone = { ...devices["iPhone 15"] }
delete iphone.defaultBrowserType
const phone = await browser.newContext({ ...iphone, colorScheme: "dark", storageState: state })
const pp = await phone.newPage()
await shot(pp, "phone-home", "/")
await shot(pp, "phone-film", `/items/${sintel.id}`)
await phone.close()

const tvCtx = await browser.newContext({ viewport: { width: 1920, height: 1080 }, deviceScaleFactor: 1, colorScheme: "dark", storageState: state })
await tvCtx.addInitScript(() => localStorage.setItem("stroopwafelcast.tv", "on"))
await shot(await tvCtx.newPage(), "tv-home", "/")
await tvCtx.close()

await episode(state, libs)

// Now the made-up channels, for the guide (a window without the music queue).
await addLiveTv()
await waitForTasks()
// The guide and the radio are half as wide as the rest on the website: a smaller window, so they can be read.
const guideCtx = await browser.newContext({ viewport: { width: 1024, height: 640 }, deviceScaleFactor: 2, colorScheme: "dark", storageState: state })
const live = await guideCtx.newPage()
await shot(live, "guide", "/live-tv?view=guide")
await radio(live)
await live.getByTestId("radio-bar").getByRole("button", { name: /close|stop/i }).click()
await live.setViewportSize({ width: 1440, height: 900 })
await liveChannel(live)
await guideCtx.close()

await browser.close()
