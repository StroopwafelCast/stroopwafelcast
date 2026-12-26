// Headless smoke walkthrough: setup wizard → scans → admin (libraries, needs attention) → library grid/table
// → item pages → kitchen sink → sign-out/in.
// Run via scripts/e2e.sh, which starts an isolated API (fresh temp data dir) + Vite on spare ports.
import { execFileSync } from "node:child_process"
import {
  closeSync,
  copyFileSync,
  cpSync,
  existsSync,
  mkdirSync,
  openSync,
  readFileSync,
  renameSync,
  writeSync,
} from "node:fs"
import { basename, dirname } from "node:path"
import { chromium } from "playwright"

const BASE = process.env.BASE ?? "http://localhost:5174"
const OUT = process.env.OUT
const MEDIA = process.env.MEDIA
// Not a system media player: no media keys or desktop media controls (see scripts/e2e.sh).
const browser = await chromium.launch({
  headless: true,
  args: ["--disable-features=HardwareMediaKeyHandling"],
})
// The notices of new sign-ins would cover what the steps click: every context here is a new device.
const newContext = browser.newContext.bind(browser)
browser.newContext = async (options) => {
  const context = await newContext(options)
  await context.route("**/api/auth/sign-ins", (route) =>
    route.fulfill({ json: [] })
  )
  return context
}
const ctx = await browser.newContext({
  viewport: { width: 1920, height: 1080 },
  colorScheme: "dark",
})
// Who paused a video, for a failure's report.
await ctx.addInitScript(() => {
  window.__pauses = []
  const pause = HTMLMediaElement.prototype.pause
  HTMLMediaElement.prototype.pause = function () {
    window.__pauses.push(
      `${new Date().toISOString()} at ${this.currentTime.toFixed(2)}: ${new Error().stack}`
    )
    return pause.call(this)
  }
})
const page = await ctx.newPage()
const errors = []
/** Set while a step makes the speed test fail on purpose: its 503s aren't errors. */
let speedTestFails = false
/** Set while channels StroopwafelCast converts are first played: the proxy's 409 ("converted from now on, ask again") isn't an error. */
let convertingChannels = false
/** Set while the wizard gives a folder that the server must refuse: its 400 isn't an error. */
let refusingFolder = false
// A failed step: keep a picture and the page text of where it got stuck. (A top-level await that rejects ends up here.)
process.on("uncaughtException", async (e) => {
  console.log(String(e?.stack ?? e))
  console.log("URL", page.url())
  await page.screenshot({ path: `${OUT}/failure.png` }).catch(() => {})
  console.log(
    "pause() calls:",
    await page.evaluate(() => window.__pauses?.slice(-5)).catch(() => "?")
  )
  console.log(
    (
      await page
        .locator("body")
        .innerText()
        .catch(() => "")
    ).slice(0, 2000)
  )
  process.exit(1)
})
page.on("console", (m) => {
  if (m.type() === "warning" && /Error in route match/.test(m.text()))
    console.log(`console: ${m.text()}`)
  if (m.type() !== "error" || /status of 401/.test(m.text())) return
  if (speedTestFails && /status of 503/.test(m.text())) return
  if (convertingChannels && /status of 409/.test(m.text())) return
  if (refusingFolder && /status of 400/.test(m.text())) return
  errors.push(`console: ${m.text()}`)
  console.log(`console: ${m.text()}`)
})
page.on("pageerror", (e) => {
  errors.push(`pageerror: ${e.message}`)
  console.log(`pageerror: ${e.message}`)
})
const shot = (name) => page.screenshot({ path: `${OUT}/${name}.png` })
const t0 = Date.now()
const step = (msg) =>
  console.log(`[${((Date.now() - t0) / 1000).toFixed(1)}s] ${msg}`)

await page.goto(BASE + "/")
await page.waitForURL("**/setup")
step("redirected to /setup")
const next = () => page.getByRole("button", { name: "Next" }).click()
const heading = (name) =>
  page.getByRole("heading", { name, exact: true }).waitFor()
await heading("Welcome to StroopwafelCast")
await shot("01-setup-welcome")
await next()
await page.fill("#username", "admin")
await page.fill("#password", "correct horse")
await page.fill("#confirm", "correct horse")
await shot("01-setup-account")
await page.click("button[type=submit]")
await heading("Your media")
// A reload goes on where the wizard was.
await page.goto(BASE + "/")
await heading("Your media")
step("account created, and the wizard goes on after a reload")
// A key of the test's own before any scan (never the built-in one), set as Administration → Metadata fetching does.
const keySet = await page.request.put(`${BASE}/api/admin/metadata`, {
  headers: { "X-StroopwafelCast-Request": "1" },
  data: {
    defaultLanguage: "en-US",
    tmdb: true,
    tmdbApiKey: "e2e",
    lyrics: true,
    lrclibUrl: null,
  },
})
if (!keySet.ok()) throw new Error(`setting the TMDB key: ${keySet.status()}`)
// The folder picker: go to the media folder by its path, select the library's folder in it, Choose. `place`: a library
// that's there already, a place of its own.
async function browseTo(path, { place, shotName } = {}) {
  await page.getByRole("button", { name: "Browse" }).click()
  const picker = page.getByRole("dialog", { name: "Choose a folder" })
  await picker.getByTestId("browse-entry").first().waitFor()
  await picker.getByLabel("Path").fill(dirname(path))
  await picker.getByLabel("Path").press("Enter")
  const entry = picker
    .getByTestId("browse-entry")
    .filter({ hasText: new RegExp(`^${basename(path)}$`) })
  await entry.click()
  if (place)
    await picker.getByRole("button", { name: place, exact: true }).waitFor()
  await page.waitForTimeout(200)
  if (shotName) await shot(shotName)
  await picker.getByRole("button", { name: "Choose" }).click()
  await picker.waitFor({ state: "detached" })
  const value = await page.getByLabel("Folder", { exact: true }).inputValue()
  if (value !== path) throw new Error(`Browse filled in ${value}`)
}

await page.getByRole("checkbox", { name: "Movies" }).click()
await page.getByRole("checkbox", { name: "TV shows" }).click()
await page.getByRole("checkbox", { name: "Music" }).click() // by accident
await shot("02-setup-media")
await next()
await heading("Your movies")
const folder = page.getByLabel("Folder", { exact: true })
await folder.fill(`${MEDIA}/Nowhere`)
await next()
await page.getByText("Folder not found or not reachable.").waitFor()
await heading("Your movies")
await folder.fill(`${MEDIA}/Films`)
// What's switched off here is off on the next page too, until it's switched on there.
const tmdb = page.getByRole("switch", { name: /from TMDB/ })
const tmdbIs = (on) =>
  page.getByRole("switch", { name: /from TMDB/, checked: on }).waitFor()
await page.getByRole("button", { name: "Options" }).click()
await tmdbIs(true)
await tmdb.click()
await next()
await heading("Your TV shows")
await tmdbIs(false)
await tmdb.click()
await page.getByRole("button", { name: "Back" }).click()
await heading("Your movies")
await tmdbIs(false)
await tmdb.click()
step("options carry over to the next page")
await next()
await heading("Your TV shows")
{
  await page.getByRole("button", { name: "Browse" }).click()
  const picker = page.getByRole("dialog", { name: "Choose a folder" })
  await picker.getByTestId("browse-entry").first().waitFor()
  const opened = await picker.getByLabel("Path").inputValue()
  if (opened !== MEDIA)
    throw new Error(`Browse opened at ${opened}, not next to the films`)
  await picker.getByRole("button", { name: "Cancel" }).click()
  await picker.waitFor({ state: "detached" })
  step("Browse opens next to the folder of the page before")
}
// The films' folder: the server turns it down at the end, and the wizard comes back here.
await folder.fill(`${MEDIA}/Films`)
await next()
await heading("Your music")
await page.getByRole("button", { name: "Skip" }).click()
await heading("Ready")
refusingFolder = true
await page.getByRole("button", { name: "Finish" }).click()
await page.getByText(/^Already used by the library/).waitFor()
refusingFolder = false
await heading("Your TV shows")
await browseTo(`${MEDIA}/Series`, { shotName: "02-setup-folder-picker" })
await next()
await heading("Ready")
await shot("02-setup-ready")
await page.getByRole("button", { name: "Finish" }).click()
await page.waitForURL(BASE + "/")
step("libraries added")
await page.getByRole("link", { name: "All tasks" }).waitFor()
step("the homepage opens the tasks menu after the wizard")
// The wizard names them Movies and TV shows; the rest of the walkthrough has names of its own.
for (const l of await (
  await page.request.get(`${BASE}/api/libraries`)
).json()) {
  const renamed = await page.request.put(`${BASE}/api/libraries/${l.id}`, {
    headers: { "X-StroopwafelCast-Request": "1" },
    data: { ...l, name: l.type === "Movies" ? "Films" : "Series" },
  })
  if (!renamed.ok()) throw new Error(`renaming ${l.name}: ${renamed.status()}`)
}
await page.reload()
await page
  .getByTestId("home-empty")
  .or(page.getByRole("region", { name: /^Recently added/ }).first())
  .waitFor()
if (await page.getByRole("heading", { name: "Libraries" }).count())
  throw new Error("Home still has a Libraries section")
step("home")
await shot("03-home")

// Installable: the manifest is served and Chromium has no objection (iPhones use apple-touch-icon and the meta tags).
{
  const manifest = await page.evaluate(async () => {
    const link = document.querySelector("link[rel=manifest]")
    const res = await fetch(link.href)
    return { type: res.headers.get("content-type"), json: await res.json() }
  })
  if (manifest.json.display !== "standalone" || manifest.json.icons.length < 3)
    throw new Error(`Unexpected manifest: ${JSON.stringify(manifest)}`)
  const cdp = await ctx.newCDPSession(page)
  const { installabilityErrors } = await cdp.send(
    "Page.getInstallabilityErrors"
  )
  await cdp.detach()
  if (installabilityErrors.length)
    throw new Error(`Not installable: ${JSON.stringify(installabilityErrors)}`)
  step(`installable (${manifest.type})`)
}

// Adding a library scans it. Wait for the queue to drain (the API reports running/queued scans).
async function waitForScans() {
  for (let i = 0; i < 300; i++) {
    const scans = await (await page.request.get(BASE + "/api/scans")).json()
    if (scans.scans.length === 0) return scans
    await page.waitForTimeout(200)
  }
  throw new Error("scans did not finish")
}
const scans = await waitForScans()
step(
  `scans done (ffprobe ${scans.ffprobe.found ? scans.ffprobe.version : "missing"})`
)

// Home: Recently Added per library.
await page.goto(BASE + "/")
await page
  .getByRole("region", { name: "Recently added in Films" })
  .getByText("Big Buck Bunny")
  .waitFor()
await page
  .getByRole("region", { name: "Recently added in Series" })
  .getByText("Example Show")
  .waitFor()
// The hover ring of a card in a row isn't cut off at the top.
await page
  .getByRole("region", { name: "Recently added in Films" })
  .getByRole("link", { name: /Big Buck Bunny/ })
  .hover()
await page.waitForTimeout(300)
await shot("03b-home-recent")
step("home: recently added")

await page.goto(BASE + "/admin")
await page.getByRole("cell", { name: "Films", exact: true }).waitFor()
await page.getByText("2 movies").waitFor()
await page.getByText("1 show · 5 episodes").waitFor()
await page.waitForTimeout(200)
await shot("04-admin")
step("admin: counts after scan")

// Scan now: the generation goes up and the table refreshes.
await page.getByRole("button", { name: "Scan Films" }).click()
await waitForScans()
await page.getByRole("button", { name: "Scan Films" }).waitFor()
step("admin: scan now")

await page.getByRole("button", { name: "Edit Films" }).click()
await page.getByRole("dialog").getByText("Edit library").waitFor()
await page.getByRole("dialog").getByRole("tab", { name: "Metadata" }).click()
await page
  .getByRole("switch", { name: /Automatically add to collection/ })
  .waitFor()
await page.waitForTimeout(200)
await shot("05-admin-edit-dialog")
await page.keyboard.press("Escape")
await page.getByRole("dialog").waitFor({ state: "detached" })

await page.getByText("TMDB", { exact: true }).waitFor() // the fake TMDB answered
await page.getByRole("tab", { name: /Needs attention/ }).click()
await page.getByText("No episode number", { exact: true }).waitFor()
await page.getByText("Only extras", { exact: true }).waitFor()
await page.getByText("No TMDB match", { exact: true }).waitFor() // Second Movie
await page.waitForTimeout(200)
await shot("05b-admin-needs-attention")
step("admin: needs attention")

// Remove a library through the confirm dialog.
await page.getByRole("tab", { name: "Libraries" }).click()
await page.getByRole("button", { name: "Add", exact: true }).click()
await page.getByRole("menuitem", { name: "Movies" }).click()
const addDialog = page.getByRole("dialog")
await addDialog.getByLabel("Name", { exact: true }).fill("Temp")
await browseTo(`${MEDIA}/Other`, { place: "Films" })
await addDialog.getByText(/^\d+ items?$/).waitFor()
await addDialog
  .getByRole("button", { name: "Add library", exact: true })
  .click()
await addDialog.waitFor({ state: "detached" })
await page.getByRole("button", { name: "Remove Temp" }).click()
await page.getByRole("alertdialog").waitFor()
await page.waitForTimeout(200)
await shot("05d-admin-remove-confirm")
await page
  .getByRole("alertdialog")
  .getByRole("button", { name: "Remove" })
  .click()
// The message comes when the server removed it. The table is hidden from getByRole while the dialog is open.
await page.getByText("Removed Temp").waitFor()
await page
  .getByRole("cell", { name: "Temp", exact: true })
  .waitFor({ state: "detached" })
step("admin: removed a library via confirm")

// Libraries in the admin's order: drag Series to the top, and the sidebar lists it first; then put it back.
{
  const libraryOrder = async () =>
    (await (await page.request.get(BASE + "/api/libraries")).json()).map(
      (l) => l.name
    )
  const sidebarLibraries = () =>
    page
      .locator('a[data-sidebar="menu-button"][href^="/libraries/"]')
      .evaluateAll((links) => links.map((a) => a.textContent ?? ""))
  const before = await libraryOrder()
  const seriesAt = before.indexOf("Series")
  if (seriesAt < 1) throw new Error(`libraries before the drag: ${before}`)
  const seriesRow = page
    .getByTestId("admin-libraries")
    .getByRole("row")
    .filter({ has: page.getByRole("cell", { name: "Series", exact: true }) })
  // dnd-kit listens for the arrows a tick after Space picks the row up, and measures between moves: a person's pace.
  await seriesRow.getByTestId("drag-handle").focus()
  await page.keyboard.press("Space")
  await page.waitForTimeout(150)
  for (let i = 0; i < seriesAt; i++) {
    await page.keyboard.press("ArrowUp")
    await page.waitForTimeout(100)
  }
  await page.keyboard.press("Space")
  for (let i = 0; (await libraryOrder())[0] !== "Series"; i++) {
    if (i > 50)
      throw new Error("dragging Series to the top didn't reorder the libraries")
    await page.waitForTimeout(100)
  }
  for (let i = 0; !(await sidebarLibraries())[0]?.includes("Series"); i++) {
    if (i > 50)
      throw new Error(`the sidebar didn't follow: ${await sidebarLibraries()}`)
    await page.waitForTimeout(100)
  }
  await shot("05e-admin-library-order")
  const libraries = await (
    await page.request.get(BASE + "/api/libraries")
  ).json()
  const id = (name) => libraries.find((l) => l.name === name).id
  const back = await page.request.post(
    `${BASE}/api/libraries/${id("Series")}/move`,
    {
      headers: { "X-StroopwafelCast-Request": "1" },
      data: { after: id(before[seriesAt - 1]) },
    }
  )
  if (!back.ok()) throw new Error(`moving Series back: ${back.status()}`)
  if ((await libraryOrder()).join() !== before.join())
    throw new Error(`libraries after moving back: ${await libraryOrder()}`)
  await page.reload()
  step("admin: libraries dragged into the sidebar's order")
}
await waitForScans()

// Library pages: poster grid with a local poster, table view, item pages.
await page.getByRole("link", { name: "Films", exact: true }).click()
await page.getByText("2 movies").waitFor()
const poster = page.locator("img[src^='/api/images/']").first()
await poster.waitFor()
await page.waitForFunction(() =>
  [...document.querySelectorAll("img[src^='/api/images/']")].every(
    (i) => i.complete && i.naturalWidth > 0
  )
)
await shot("07-library-grid")
step("library grid with poster")
async function viewMenu(choice) {
  await page.getByRole("button", { name: "View" }).click()
  await page.getByRole("menuitemradio", { name: choice }).click()
  await page.keyboard.press("Escape")
  await page.getByRole("menu").waitFor({ state: "detached" })
}
await viewMenu("Table")
await page.getByRole("columnheader", { name: /Direct play/ }).waitFor()
await page.getByText("Audio", { exact: true }).first().waitFor()
await shot("08-library-table")
step("library table")
await page
  .getByRole("link", { name: /Big Buck/ })
  .first()
  .click()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
// Plays directly: no badge (only problems get one).
if (await page.getByText(/^Direct play$/).count())
  throw new Error(
    "a directly playable movie shouldn't show a playability badge"
  )
await page.getByText(/large and lovable rabbit/).waitFor() // TMDB overview
await page.getByText("Ada Actor").waitFor() // cast
await page.getByText("Dee Director").waitFor() // crew line
// The backdrop is the whole window's background (fixed, dimmed), behind the page; the art isn't pushed down by it.
const backdrop = await page.getByTestId("item-backdrop").boundingBox()
const heroArt = await page.getByTestId("item-art").boundingBox()
if (
  !backdrop ||
  backdrop.x !== 0 ||
  backdrop.y !== 0 ||
  backdrop.width !== 1920 ||
  backdrop.height !== 1080 ||
  heroArt.y > 100
)
  throw new Error(`backdrop ${JSON.stringify(backdrop)}, art at ${heroArt.y}`)
await page.waitForTimeout(200)
await shot("09-movie")
step("movie page with TMDB metadata and cast")

// A cast member's page, with the bio fetched from TMDB on the first visit.
await page.getByRole("link", { name: /Ada Actor/ }).click()
await page.getByRole("heading", { name: "Ada Actor" }).waitFor()
await page.getByText(/invented actor/).waitFor()
await page.getByText(/Born .+ in Testville/).waitFor()
await page.waitForTimeout(200)
await shot("09c-person")
step("person page with a bio from TMDB")
await page.goBack()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()

// A genre opens the library filtered by it; Surprise me picks from what's shown (here, only this film).
await page.getByRole("link", { name: "Animation", exact: true }).click()
await page.waitForURL(/genres=/)
await page.getByText(/^1 of \d+ movies$/).waitFor()
await page.getByTestId("surprise-me").click()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
step("a genre opens the library filtered by it; Surprise me picks from it")
await page.goBack()
await page.getByTestId("surprise-me").waitFor()
await page.goBack()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()

// Back from an item must show the library again. The grid used to stay empty: with cached items it mounted in the
// same commit as its scroll container and measured it before the ref was attached.
const libraryCards = page.locator(
  "[data-testid=library-scroll] a[href^='/items/']"
)
async function expectCards(where) {
  await libraryCards.first().waitFor({ timeout: 5000 })
  const n = await libraryCards.count()
  if (n !== 2) throw new Error(`${where}: ${n} items instead of 2`)
}
await page.goBack()
await expectCards("table after Back")
await viewMenu("Grid")
await expectCards("grid")
await libraryCards.first().click()
await page.getByRole("heading", { level: 1 }).waitFor()
await page.goBack()
await expectCards("grid after Back")
await page.setViewportSize({ width: 390, height: 844 })
await libraryCards.first().click()
await page.getByRole("heading", { level: 1 }).waitFor()
await page.goBack()
await expectCards("phone grid after Back")
// The toolbar (filter, sort, view) fits a phone without scrolling sideways.
const overflow = await page.evaluate(() => {
  const bar = document.querySelector(
    "[data-testid=library-scroll]"
  ).previousElementSibling
  return Math.max(
    document.documentElement.scrollWidth - window.innerWidth,
    bar.scrollWidth - bar.clientWidth
  )
})
if (overflow > 0) throw new Error(`phone toolbar overflows by ${overflow}px`)
await shot("07c-phone-library")
await page.setViewportSize({ width: 1920, height: 1080 })
step("Back returns to a filled grid and table (desktop and phone)")

// Played and favourite on the movie page, then the library's filters.
const showing = (n) =>
  page.waitForFunction(
    (n) =>
      document.querySelectorAll(
        "[data-testid=library-scroll] a[href^='/items/']"
      ).length === n,
    n
  )
await page
  .getByRole("link", { name: /Big Buck/ })
  .first()
  .click()
// Outline buttons get a (subtle) hover background in dark mode too.
const moreButton = page.getByRole("button", { name: "More actions" })
const background = () =>
  moreButton.evaluate((b) => getComputedStyle(b).backgroundColor)
const resting = await background()
await moreButton.hover()
await page.waitForTimeout(150)
const hovered = await background()
if (hovered === resting)
  throw new Error(`outline button has no hover state (${resting})`)
// The row is Play and the favourite; played and the admin's actions are in the ⋯ menu right after the favourite.
const rowOrder = await moreButton.evaluate((b) =>
  [...b.parentElement.children].map(
    (c) => c.getAttribute("aria-label") ?? c.textContent.trim()
  )
)
if (
  rowOrder.at(-1) !== "More actions" ||
  !/favourites/.test(rowOrder.at(-2) ?? "") ||
  rowOrder.some((label) => /Played|Identify|Refresh|Collections/i.test(label))
)
  throw new Error(`item actions: ${JSON.stringify(rowOrder)}`)
await page.waitForTimeout(50)
await shot("09f-button-hover")
await moreButton.click()
for (const name of ["Identify…", "Refresh metadata", "Collections…"])
  await page.getByRole("menuitem", { name }).waitFor()
await page.waitForTimeout(150)
await shot("09f-item-more-menu")
await page.getByRole("menuitem", { name: "Mark played" }).click()
await page.getByRole("menu").waitFor({ state: "detached" })
await page.mouse.move(0, 0)
await moreButton.click()
await page.getByRole("menuitem", { name: "Mark unplayed" }).waitFor()
await page.keyboard.press("Escape")
await page.getByRole("menu").waitFor({ state: "detached" })
await page.getByRole("button", { name: "Add to favourites" }).click()
await page.getByRole("button", { name: "Remove from favourites" }).waitFor()
await page.waitForTimeout(200)
await shot("09e-movie-played")
await page.goBack()
await libraryCards
  .filter({ hasText: "Big Buck Bunny" })
  .locator("[title=Played]")
  .waitFor()
await libraryCards
  .filter({ hasText: "Big Buck Bunny" })
  .locator("[title=Favourite]")
  .waitFor()
await page.getByRole("button", { name: "Filter" }).click()
const filters = page.getByRole("dialog")
await filters.getByRole("button", { name: "Played", exact: true }).click()
await showing(1)
await page.getByText("1 of 2 movies").waitFor()
await page.waitForTimeout(200)
await shot("07b-library-filter")
await filters.getByRole("button", { name: "Played", exact: true }).click()
await filters.getByText("Animation").click()
await showing(1)
await filters.getByRole("button", { name: "Clear" }).click()
await showing(2)
await page.keyboard.press("Escape")
step("played, favourite and filters")

// Right-click opens the item menu: played, favourite and (admins) Identify and Refresh.
const second = libraryCards.filter({ hasText: "Second Movie" })
await second.click({ button: "right" })
const itemMenu = page.getByRole("menu")
await itemMenu.getByRole("menuitem", { name: "Identify…" }).waitFor()
await itemMenu.getByRole("menuitem", { name: "Refresh metadata" }).waitFor()
await page.waitForTimeout(150)
await shot("07d-context-menu")
await itemMenu.getByRole("menuitem", { name: "Mark played" }).click()
await second.locator("[title=Played]").waitFor()
await second.click({ button: "right" })
await page
  .getByRole("menu")
  .getByRole("menuitem", { name: "Mark unplayed" })
  .click()
await second.locator("[title=Played]").waitFor({ state: "detached" })
step("context menu: played on and off")

// Poster size is a per-device setting that survives a reload.
const cardWidth = () =>
  libraryCards.first().evaluate((a) => a.getBoundingClientRect().width)
const mediumWidth = await cardWidth()
await viewMenu("Large")
await page.waitForFunction(
  (w) =>
    document
      .querySelector("[data-testid=library-scroll] a[href^='/items/']")
      .getBoundingClientRect().width >
    w + 20,
  mediumWidth
)
await page.reload()
await libraryCards.first().waitFor()
if ((await cardWidth()) <= mediumWidth + 20)
  throw new Error("the poster size was lost on reload")
await viewMenu("Medium")
step("poster size")

// Identify the unmatched movie by its IMDb id.
await page
  .getByRole("link", { name: /Second Movie/ })
  .first()
  .click()
await page.getByRole("heading", { name: "Second Movie" }).waitFor()
await page.getByText("Not matched on TMDB").waitFor()
await page.getByRole("button", { name: "More actions" }).click()
await page.getByRole("menuitem", { name: "Identify…" }).click()
const identify = page.getByRole("dialog")
await identify.getByLabel("IMDb ID").fill("tt0110413")
await identify.getByRole("button", { name: "Search" }).click()
const result = identify
  .getByRole("list", { name: "TMDB results" })
  .getByRole("button", { name: /Léon: The Professional/ })
await result.waitFor()
await page.waitForTimeout(200)
await shot("09b-identify")
await result.click()
await identify.waitFor({ state: "detached" })
await page.getByRole("heading", { name: "Léon: The Professional" }).waitFor()
await page.getByText("Jean Actor").waitFor()
step("identified by IMDb id")

// Léon and Big Buck Bunny are both in the (invented) Test Films Collection: two films here, so it shows.
await page
  .getByRole("region", { name: "Part of Test Films Collection" })
  .getByRole("link", { name: /Big Buck Bunny/ })
  .waitFor()
await page.getByRole("link", { name: "Part of Test Films Collection" }).click()
await page.getByRole("heading", { name: "Test Films Collection" }).waitFor()
await page.getByText("2 of 3 movies").waitFor()
await page.getByText("Two invented films that belong together.").waitFor()
await page.waitForTimeout(200)
await shot("09d-collection")
await page.getByRole("link", { name: "Films", exact: true }).click()
await viewMenu("Collections")
await page
  .getByTestId("library-collections")
  .getByRole("link", { name: /Test Films Collection/ })
  .waitFor()
// Only the chevron opens a library's entries in the sidebar, not showing one of them.
if (await page.getByRole("link", { name: "Genres", exact: true }).count())
  throw new Error("the sidebar opened a library's entries by itself")
await viewMenu("Grid")
step("collections: the row on a film, its page, the library's Collections view")

// The sidebar: a movie library's chevron opens its Collections, Unplayed and Genres.
await page.getByTestId("library-toggle").first().click()
await page.getByRole("link", { name: "Genres", exact: true }).click()
await page
  .getByTestId("genre-rows")
  .getByRole("region", { name: "Animation" })
  .getByRole("link", { name: /Big Buck Bunny/ })
  .waitFor()
await shot("09e-genres")
await page.getByRole("link", { name: "Collections", exact: true }).click()
await page.getByTestId("library-collections").waitFor()
await page.getByRole("link", { name: "Unplayed", exact: true }).click()
await page.waitForURL(/played=unplayed/)
// Shows get Unplayed and Genres too; collections are films only.
const seriesEntry = page
  .locator("[data-sidebar=menu-item]")
  .filter({ has: page.getByRole("link", { name: "Series", exact: true }) })
await seriesEntry.getByTestId("library-toggle").click()
if (await seriesEntry.getByRole("link", { name: "Collections" }).count())
  throw new Error("a shows library offers collections")
await seriesEntry.getByRole("link", { name: "Genres" }).click()
await page
  .getByTestId("genre-rows")
  .getByRole("region", { name: "Comedy" })
  .getByRole("link", { name: /Example Show/ })
  .waitFor()
step("sidebar: a library's Unplayed and Genres (and Collections for films)")

// An admin's own collection: made from a film's menu; taking its only film out deletes it.
await page.getByRole("link", { name: "Films", exact: true }).click()
await libraryCards.filter({ hasText: "Big Buck" }).click({ button: "right" })
await page.getByRole("menuitem", { name: "Collections…" }).click()
const picker = page.getByTestId("collection-picker")
await picker.getByRole("combobox").fill("Rainy days")
await picker
  .getByRole("option", { name: /New collection “Rainy days”/ })
  .click()
await picker.getByRole("option", { name: /Rainy days.*1 movie/ }).waitFor()
await shot("09f-collection-picker")
await page.keyboard.press("Escape")
await libraryCards.filter({ hasText: "Big Buck" }).click()
const rainy = page.getByRole("region", { name: "Part of Rainy days" })
await rainy.getByText("No other movies in it yet.").waitFor()
await rainy.getByRole("link", { name: "Part of Rainy days" }).click()
await page.getByRole("heading", { name: "Rainy days" }).waitFor()
await page
  .getByRole("button", { name: "Remove Big Buck Bunny from this collection" })
  .click()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
await rainy.waitFor({ state: "detached" })
step(
  "collections: an admin makes one from a film's menu, its last film out deletes it"
)

// A new collection from the library's Collections layout: name, description, image and two films; then edited.
{
  await page.getByRole("link", { name: "Films", exact: true }).click()
  await viewMenu("Collections")
  await page.getByRole("button", { name: "New collection" }).click()
  const making = page.getByRole("dialog")
  await making.getByLabel("Name").fill("Weekend")
  await making.getByLabel("Description").fill("Two for Saturday.")
  await making.getByTestId("collection-image").setInputFiles({
    name: "weekend.png",
    mimeType: "image/png",
    buffer: Buffer.from(
      "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==",
      "base64"
    ),
  })
  const films = making.getByTestId("new-collection-films")
  await films.getByRole("option", { name: /Big Buck Bunny/ }).click()
  await films.getByRole("option", { name: /Léon/ }).click()
  await shot("09g-new-collection")
  await making.getByRole("button", { name: "Make collection" }).click()
  await page.getByRole("heading", { name: "Weekend" }).waitFor()
  await page.getByText("Two for Saturday.").waitFor()
  await page.getByText("2 movies", { exact: true }).waitFor()
  const weekend = new URL(page.url()).pathname.split("/").pop()
  const made = await (
    await page.request.get(`${BASE}/api/collections/${weekend}`)
  ).json()
  if (!made.customImage || !made.poster)
    throw new Error(
      `the new collection has no image of its own: ${JSON.stringify(made)}`
    )
  await page.getByRole("button", { name: "Edit the collection" }).click()
  const editing = page.getByRole("dialog")
  await editing.getByLabel("Description").fill("Two for Sunday.")
  await editing.getByRole("button", { name: "Save" }).click()
  await page.getByText("Two for Sunday.").waitFor()
  await page.getByRole("button", { name: "Delete the collection" }).click()
  await page
    .getByRole("alertdialog")
    .getByRole("button", { name: "Delete" })
    .click()
  await page.getByTestId("library-collections").waitFor()
  step(
    "collections: a new one from the library (name, description, image, films), edited, deleted"
  )
}

await page.getByRole("link", { name: "Series", exact: true }).click()
await page.getByText("1 show", { exact: true }).waitFor()
await page
  .getByRole("link", { name: /Example Show/ })
  .first()
  .click()
await page.getByRole("heading", { name: "Example Show" }).waitFor()
const tabNames = await page.getByRole("tab").allInnerTexts()
if (tabNames.at(-1) !== "Specials")
  throw new Error(`Specials should be the last tab: ${tabNames.join(", ")}`)
await page.getByRole("tab", { name: /Season 2/ }).click()
await page.getByText("S02 · unnumbered").waitFor()
await page.waitForTimeout(200)
await shot("10-series")
step("series page with an unnumbered episode")

// Back from an episode returns to the season that was open.
await page.getByRole("link", { name: /^S02E01/ }).click()
await page.getByRole("heading", { name: "Season Two Opener" }).waitFor()
await page.goBack()
await page.getByRole("tab", { name: /Season 2/, selected: true }).waitFor()
step("Back from an episode keeps the season")

// Marking a season played leaves the show partly watched: its poster shows what's left.
// In the season's own panel: for a frame Base UI keeps the previous one mounted (it checks for exit animations),
// which the production build (E2E_IMAGE) is quick enough to see.
await page.getByRole("tab", { name: /Season 1/ }).click()
const season1 = page.getByRole("tabpanel", { name: /Season 1/ })
await season1.getByRole("button", { name: "Mark all played" }).click()
await season1.getByRole("button", { name: "Mark all unplayed" }).waitFor()
await page.waitForTimeout(200)
await shot("10b-series-played")
await page.getByRole("link", { name: "Series", exact: true }).click()
await page
  .locator("[data-testid=library-scroll] [title='2 unplayed']")
  .waitFor()
step("season played; the show shows 2 left")

// ---- Playback --------------------------------------------------------------------------------
const canH264 = await page.evaluate(() =>
  document
    .createElement("video")
    .canPlayType('video/mp4; codecs="avc1.42E01E, mp4a.40.2"')
)
if (!canH264)
  throw new Error(
    "this Chromium can't play H.264/AAC: the playback checks need it"
  )
const video = page.locator("video")
const videoTime = () => video.evaluate((v) => v.currentTime)
const playerTime = async () => {
  const [now] = (await page.getByTestId("player-time").innerText()).split(" / ")
  return now
    .split(":")
    .map(Number)
    .reduce((t, n) => t * 60 + n, 0)
}
const showControls = () => page.mouse.move(400 + Math.random() * 50, 300)
// Converted streams still running: ffmpeg reading our media into a pipe. Counted from ps in JS: pgrep -f through a
// shell also matches that shell, whose command line contains the pattern.
const remuxProcesses = () =>
  execFileSync("ps", ["-eo", "args"])
    .toString()
    .split("\n")
    .filter(
      (l) =>
        /\bffmpeg\b/.test(l.split(" ")[0]) &&
        l.includes(`file:${MEDIA}`) &&
        l.trimEnd().endsWith("pipe:1")
    ).length

// Big Buck: H.264/AAC MKV plays directly; a Windows-1252 sidecar shows; a seek; leaving makes a resume point.
await page.getByRole("link", { name: "Films", exact: true }).click()
await page
  .getByRole("link", { name: /Big Buck/ })
  .first()
  .click()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
await page.getByRole("button", { name: "Play", exact: true }).click()
await page.getByTestId("player").waitFor()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.5
)
if ((await video.getAttribute("data-method")) !== "direct")
  throw new Error(
    `Big Buck should play directly, not ${await video.getAttribute("data-method")}`
  )
await showControls()
await page.getByRole("button", { name: "Subtitles" }).click()
await page.getByRole("menuitemradio", { name: /English/ }).click()
await page.getByRole("menu").waitFor({ state: "hidden" }) // picking a track closes the menu
await page
  .getByTestId("subtitle-cue")
  .filter({ hasText: "Café au lait" })
  .waitFor()
await showControls()
await page.waitForTimeout(200)
await shot("15-player")
const filmPlayerUrl = page.url()
const beforeSeek = await videoTime()
await page.keyboard.press("ArrowRight")
await page.waitForFunction(
  (t) => document.querySelector("video").currentTime >= t + 8,
  beforeSeek
)
await page.waitForTimeout(3000) // no pointer movement while playing: the controls hide
if (await page.getByRole("button", { name: "Back", exact: true }).isVisible())
  throw new Error("the player's controls didn't hide while playing")
await page.keyboard.press("ArrowDown")
await page.keyboard.press("ArrowDown") // volume 0.8, for the next player
await showControls()
await page.getByRole("button", { name: "Back", exact: true }).click()
await page.getByRole("button", { name: /^Resume 0:1\d/ }).waitFor()
step("direct play, sidecar subtitles, seek, resume point, controls hide")

// Big Buck again: its Blu-ray subtitle (a white box, 1–15 s, authored on a 1920×1080 frame) is drawn by the player over
// the picture, without touching the stream. Where full screen is the system's (an iPhone, faked here with
// e2e-system-fullscreen) it's drawn into the picture instead, so Quality 480p transcodes a file that plays directly with
// it burned in. Both are stored per device, so they're undone after.
await page.addInitScript(() => {
  if (sessionStorage.getItem("e2e-system-fullscreen"))
    Object.defineProperty(Document.prototype, "fullscreenEnabled", {
      get: () => false,
    })
})
const playFilm = async () => {
  await page.goto(filmPlayerUrl)
  // A page load isn't a click: Chrome may refuse to start it (whether depends on what came before; against the image
  // it did), and the player offers its Play button, as it does to anyone opening a player link.
  await page.waitForFunction(
    () =>
      document.querySelector("video")?.currentTime > 0.3 ||
      document.querySelector("[data-testid=tap-to-play]")
  )
  if (await page.getByTestId("tap-to-play").isVisible())
    await page.getByTestId("tap-to-play").click()
  await page.waitForFunction(
    () => document.querySelector("video")?.currentTime > 0.3
  )
}
const pickFromMenu = async (button, item) => {
  await showControls()
  await page.getByRole("button", { name: button, exact: true }).click()
  await page.getByRole("menuitemradio", { name: item }).click()
  await page.getByRole("menu").waitFor({ state: "hidden" })
}
await playFilm()
const directSrc = await video.evaluate((v) => v.dataset.src)
await pickFromMenu("Subtitles", /Dutch/)
await page.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return (
      document.querySelector('[data-testid="picture-subtitle"]') &&
      v.currentTime > 1 &&
      v.currentTime < 14
    )
  },
  null,
  { timeout: 30_000 }
)
// The box lands where it was authored (660–1260 × 900–980 of 1920×1080), on the same stream.
const placed = await page.evaluate(() => {
  const v = document.querySelector("video")
  const box = v.getBoundingClientRect()
  const r = document
    .querySelector('[data-testid="picture-subtitle"]')
    .getBoundingClientRect()
  const aspect = v.videoWidth / v.videoHeight
  let w = box.width
  let h = w / aspect
  if (h > box.height) {
    h = box.height
    w = h * aspect
  }
  return {
    x: (r.left - box.left - (box.width - w) / 2) / w,
    y: (r.top - box.top - (box.height - h) / 2) / h,
    width: r.width / w,
    src: v.dataset.src,
    method: v.dataset.method,
  }
})
if (
  Math.abs(placed.x - 660 / 1920) > 0.01 ||
  Math.abs(placed.y - 900 / 1080) > 0.01 ||
  Math.abs(placed.width - 600 / 1920) > 0.01
)
  throw new Error(
    `the drawn subtitle isn't where it was authored: ${JSON.stringify(placed)}`
  )
if (placed.src !== directSrc || placed.method !== "direct")
  throw new Error(
    `picking a picture subtitle changed the stream: ${placed.method} ${placed.src}`
  )
await showControls()
await page.waitForTimeout(200)
await shot("15b-player-picture-subtitle")
await pickFromMenu("Subtitles", "Off")
await page
  .locator('[data-testid="picture-subtitle"]')
  .waitFor({ state: "detached" })
step(
  "a Blu-ray subtitle is drawn by the player where it was authored, on the same stream"
)

await page.evaluate(() => sessionStorage.setItem("e2e-system-fullscreen", "1"))
await playFilm()
await pickFromMenu("Quality", "480p")
await page.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return (
      v?.dataset.method === "transcode" &&
      v.dataset.src.includes("quality=480") &&
      v.videoHeight === 480 &&
      !v.paused
    )
  },
  null,
  { timeout: 30_000 }
)
await showControls()
await page.getByRole("button", { name: "Quality", exact: true }).click()
const playbackStatus = await page.getByTestId("playback-status").innerText()
if (
  !/Transcoding on the (GPU|CPU): H\.264 → H\.264 854×480/.test(playbackStatus)
)
  throw new Error(`playback status: ${playbackStatus}`)
await page.keyboard.press("Escape")
await pickFromMenu("Subtitles", /Dutch/)
await page.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return (
      v?.dataset.src?.includes("burn=e") &&
      v.currentTime > 2 &&
      v.currentTime < 14 &&
      !v.paused
    )
  },
  null,
  { timeout: 30_000 }
)
await page.waitForTimeout(500)
// The box lands where it was authored: 660–1260 × 900–980 of 1920×1080 is 294–560 × 400–436 at 854×480.
const burned = await video.evaluate((v) => {
  const canvas = document.createElement("canvas")
  canvas.width = v.videoWidth
  canvas.height = v.videoHeight
  const g = canvas.getContext("2d")
  g.drawImage(v, 0, 0)
  const d = g.getImageData(305, 406, 240, 24).data
  let white = 0
  for (let i = 0; i < d.length; i += 4)
    if (d[i] > 200 && d[i + 1] > 200 && d[i + 2] > 200) white++
  return white / (d.length / 4)
})
if (burned < 0.9)
  throw new Error(
    `the burned-in subtitle isn't where it was authored (${burned})`
  )
await showControls()
await page.waitForTimeout(200)
await shot("15c-player-burn-in")
await pickFromMenu("Subtitles", "Off")
await pickFromMenu("Quality", /^Auto/)
await page.waitForFunction(
  () => document.querySelector("video")?.dataset.method === "direct",
  null,
  { timeout: 30_000 }
)
await page.evaluate(() => sessionStorage.removeItem("e2e-system-fullscreen"))
await showControls()
await page.getByRole("button", { name: "Back", exact: true }).click()
await page.getByRole("button", { name: /^Resume/ }).waitFor()
step(
  "with the system's full screen: quality 480p transcodes; a Blu-ray subtitle is burned in where it was authored"
)

// Léon (the identified Second Movie, 120 s): AC-3 audio is converted and fed through MSE on the film's timeline. A
// seek past what's buffered restarts the stream (in the same media source) and lands exactly; one inside it doesn't.
await page.getByRole("link", { name: "Films", exact: true }).click()
await page.getByRole("link", { name: /Léon/ }).first().click()
await page.getByRole("heading", { name: "Léon: The Professional" }).waitFor()
await page.getByText("Converts audio").waitFor() // AC-3: the one thing worth knowing
await page.getByRole("button", { name: "Play", exact: true }).click()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.5
)
const keptVolume = await video.evaluate((v) => v.volume)
if (Math.abs(keptVolume - 0.8) > 0.01)
  throw new Error(`the volume wasn't kept between players: ${keptVolume}`)
await page.keyboard.press("ArrowUp")
await page.keyboard.press("ArrowUp")
if ((await video.getAttribute("data-method")) !== "audio")
  throw new Error(
    `Léon (AC-3) should convert its audio, not ${await video.getAttribute("data-method")}`
  )
if (!(await video.evaluate((v) => v.currentSrc.startsWith("blob:"))))
  throw new Error(
    "Léon's converted stream should be fed through MSE (a blob: URL)"
  )
// The element knows the whole film (the iPhone's own player shows this length), not just what's buffered.
const elementDuration = await video.evaluate((v) => v.duration)
if (Math.abs(elementDuration - 120) > 2)
  throw new Error(
    `the element's duration is ${elementDuration}, not the film's 120 s`
  )
await showControls()
const bar = await page.getByTestId("seek-bar").boundingBox()
await page.mouse.click(bar.x + bar.width * 0.75, bar.y + bar.height / 2) // 90 s of 120: past the buffer
// data-src is the stream's URL (currentSrc is the blob: URL, which stays).
await page.waitForFunction(() => {
  const v = document.querySelector("video")
  return (
    /[?&]start=[1-9]/.test(v?.dataset.src ?? "") &&
    v.currentTime > 89 &&
    !v.paused
  )
})
const afterSeek = await playerTime()
if (afterSeek < 89 || afterSeek > 92)
  throw new Error(`after seeking to 1:30 the clock says ${afterSeek}`)
// Inside the buffer: +10 s plays on, same stream.
const restarted = await video.getAttribute("data-src")
await page.waitForFunction(() => {
  const v = document.querySelector("video")
  return (
    v.buffered.length &&
    v.buffered.end(v.buffered.length - 1) > v.currentTime + 15
  )
})
await page.keyboard.press("ArrowRight")
await page.waitForFunction(
  () => document.querySelector("video").currentTime > 99
)
if ((await video.getAttribute("data-src")) !== restarted)
  throw new Error("a seek inside the buffer restarted the stream")
await showControls()
await page.waitForTimeout(200)
await shot("15b-player-audio")
await page.getByRole("button", { name: "Back", exact: true }).click()
await page.getByRole("heading", { name: "Léon: The Professional" }).waitFor()
// Leaving keeps the position after the seeks.
const leonResume = page.getByRole("button", { name: /^Resume 1:(39|4\d)$/ })
await leonResume.waitFor({ timeout: 5000 }).catch(async (e) => {
  const buttons = await page.getByRole("button").allInnerTexts()
  throw new Error(
    `Léon's resume point after the seeks: ${buttons.filter((b) => /Play|Resume/.test(b)).join(", ")}`,
    { cause: e }
  )
})
await page.waitForTimeout(3000)
if (remuxProcesses() > 0)
  throw new Error("an ffmpeg stream is still running after leaving the player")
step(
  `audio converted (AC-3 → AAC) through MSE; seek past the buffer restarted at ${afterSeek} s, inside it kept the stream; no ffmpeg left`
)

// S02E01 is HEVC, which this Chromium can't decode: transcoded to H.264. Opened at 12 s, the stream starts exactly
// there (no keyframe to round to).
await page.getByRole("link", { name: "Series", exact: true }).click()
await page
  .getByRole("link", { name: /Example Show/ })
  .first()
  .click()
await page.getByRole("tab", { name: /Season 2/ }).click()
const seriesUrl = page.url()
await page.getByRole("link", { name: "Play S02E01" }).click()
await page.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return (
      v?.dataset.method === "transcode" &&
      v.videoWidth > 0 &&
      v.currentTime > 0.5
    )
  },
  null,
  { timeout: 30_000 }
)
await showControls()
await page.waitForTimeout(200)
await shot("15c-player-transcode")
const hevcUrl = new URL(page.url())
hevcUrl.searchParams.set("t", "12")
await page.goto(hevcUrl.toString())
await page.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return (
      v?.dataset.method === "transcode" &&
      v.videoWidth > 0 &&
      v.buffered.length > 0 &&
      !v.paused
    )
  },
  null,
  { timeout: 30_000 }
)
const landed = await video.evaluate((v) => ({
  start: Number(
    new URL(v.dataset.src, location.href).searchParams.get("start")
  ),
  buffered: v.buffered.length ? v.buffered.start(0) : -1,
}))
if (landed.start !== 12 || landed.buffered < 11.99 || landed.buffered > 12.05)
  throw new Error(`HEVC at 12 s: ${JSON.stringify(landed)}`)
const hevcItem = new URL(page.url()).pathname.split("/").pop()
await page.goto(seriesUrl)
// No resume point left on S02E01 (Next up is checked below): progress back to 0 once the player's last report is in.
await page.waitForTimeout(500)
await page.request.post(BASE + "/api/playback/progress", {
  headers: { "X-StroopwafelCast-Request": "1" },
  data: { itemId: hevcItem, positionTicks: 0, ended: false },
})
step("HEVC: transcoded, and a start lands exactly")

// An extra (a series-level Featurettes folder, as a miniseries has) plays from the show's Extras. Extras keep no resume
// point, so the player reports no progress for one.
const progressReports = []
const countProgress = (request) => {
  if (new URL(request.url()).pathname === "/api/playback/progress")
    progressReports.push(request.method())
}
page.on("request", countProgress)
await page.getByRole("link", { name: /^Play Making Of/ }).click()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.5
)
if ((await video.getAttribute("data-method")) !== "direct")
  throw new Error(
    `the extra should play directly, not ${await video.getAttribute("data-method")}`
  )
await showControls()
await page.getByRole("button", { name: "Back", exact: true }).click()
await page.getByRole("heading", { name: "Example Show" }).waitFor()
page.off("request", countProgress)
if (progressReports.length > 0)
  throw new Error(
    `the player reported progress for an extra (${progressReports.length}×)`
  )
step("an extra plays from the show's Extras, with no progress reports")

// S01E01: the subtitles inside the file, then Up next into S01E02.
await page.getByRole("tab", { name: /Season 1/ }).click()
await page.getByRole("link", { name: "Play S01E01" }).click()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.3
)
await showControls()
await page.getByRole("button", { name: "Subtitles" }).click()
await page.getByRole("menuitemradio", { name: /English/ }).click()
await page.getByRole("menu").waitFor({ state: "hidden" }) // picking a track closes the menu
await page
  .getByTestId("subtitle-cue")
  .filter({ hasText: "From inside the file" })
  .waitFor({ timeout: 15000 })
step("subtitles extracted from the file")
// Chapters: marks on the seek bar, the menu, PageDown to the next one.
const chapterMarks = await page.getByTestId("chapter-mark").count()
if (chapterMarks !== 2)
  throw new Error(`${chapterMarks} chapter marks instead of 2`)
await showControls()
await page.getByRole("button", { name: "Chapters" }).click()
await page.getByRole("menuitemradio", { name: /Part One/ }).waitFor()
await page.keyboard.press("Escape")
await page.keyboard.press("PageDown")
await page.waitForFunction(() => {
  const t = document.querySelector("video")?.currentTime
  return t >= 7.9 && t < 13
})
// The end credits (the last chapter) bring up Up next before the episode ends.
await showControls()
const seekBar = await page.getByTestId("seek-bar").boundingBox()
await page.mouse.click(
  seekBar.x + seekBar.width * 0.89,
  seekBar.y + seekBar.height / 2
)
await page.getByTestId("up-next").waitFor({ timeout: 15000 })
if (await video.evaluate((v) => v.ended))
  throw new Error("Up next came at the end, not at the end credits")
step("chapters: marks, the menu, PageDown; Up next at the end credits")
// 2× from the Speed menu; it goes on to the next episode.
await showControls()
await page.getByTestId("player-speed").click()
await page.getByRole("menuitemradio", { name: "2×" }).click()
await page.getByTestId("player-speed").filter({ hasText: "2×" }).waitFor()
const playbackRate = () => video.evaluate((v) => v.playbackRate)
if ((await playbackRate()) !== 2) throw new Error("not playing at 2×")
await shot("15d-up-next")
await page.getByRole("button", { name: "Play now" }).click()
await page.getByRole("heading", { name: /S01E02/ }).waitFor()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.3
)
if (
  (await playbackRate()) !== 2 ||
  new URL(page.url()).searchParams.get("rate") !== "2"
)
  throw new Error(`the next episode didn't keep 2× (${page.url()})`)
await showControls()
await page.getByRole("button", { name: "Back", exact: true }).click()
step("up next: S01E01 → S01E02, still at 2×")
await page.getByRole("link", { name: "Play S01E01" }).click()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.3
)
if ((await playbackRate()) !== 1)
  throw new Error("a new start didn't go back to 1×")
await showControls()
await page.getByRole("button", { name: "Back", exact: true }).click()
step("speed: anything else starts at 1×")

// Home: what was left halfway, and what comes next.
await page.goto(BASE + "/")
await page
  .getByRole("region", { name: "Continue watching" })
  .getByText("Big Buck Bunny")
  .waitFor()
await page
  .getByRole("region", { name: "Next up" })
  .getByText("Example Show")
  .waitFor()
await page.waitForTimeout(300)
await shot("03c-home-continue")
step("home: continue watching and next up")

// Phone: the player's controls fit and a tap brings them back.
await page.setViewportSize({ width: 390, height: 844 })
await page
  .getByRole("region", { name: "Continue watching" })
  .getByRole("link")
  .first()
  .click()
await page.getByTestId("player").waitFor()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.3
)
await page.waitForTimeout(3000) // controls hide while playing
await page
  .locator("video")
  .tap()
  .catch(() => page.locator("video").click())
await page.getByRole("button", { name: "Back", exact: true }).waitFor()
await shot("15e-player-phone")
const playerOverflow = await page.evaluate(
  () => document.documentElement.scrollWidth - window.innerWidth
)
if (playerOverflow > 0)
  throw new Error(`player overflows a phone by ${playerOverflow}px`)
await page.getByRole("button", { name: "Back", exact: true }).click()
step("player on a phone")

// Item pages on a phone: art above the text (a still at 16:9, not stretched), files as a list, nothing off-screen.
for (const [name, open] of [
  [
    "15f-movie-phone",
    async () => {
      await page.getByRole("link", { name: "Films", exact: true }).click()
      await page
        .getByRole("link", { name: /Big Buck/ })
        .first()
        .click()
      await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
    },
  ],
  [
    "15g-episode-phone",
    async () => {
      await page.getByRole("link", { name: "Series", exact: true }).click()
      await page
        .getByRole("link", { name: /Example Show/ })
        .first()
        .click()
      await page.getByRole("tab", { name: /Season 1/ }).click()
      await page.getByRole("link", { name: /^S01E01/ }).click()
      await page.getByRole("heading", { name: "Pilot" }).waitFor()
    },
  ],
]) {
  if (await page.getByRole("button", { name: "Toggle Sidebar" }).isVisible()) {
    await page.getByRole("button", { name: "Toggle Sidebar" }).click()
  }
  await open()
  await page.waitForTimeout(300)
  if (await page.getByRole("dialog").isVisible())
    throw new Error(`${name}: the phone drawer stayed open after navigating`)
  await shot(name)
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - window.innerWidth
  )
  if (overflow > 0)
    throw new Error(`${name}: the page is ${overflow}px wider than a phone`)
  // Below lg the backdrop is a faded banner on top, not the page's background.
  if (
    name === "15f-movie-phone" &&
    (!(await page.getByTestId("item-banner").isVisible()) ||
      (await page.getByTestId("item-backdrop").isVisible()))
  )
    throw new Error("a phone should show the backdrop as a banner")
}
const still = await page.getByTestId("item-art").boundingBox()
if (still && Math.abs(still.width / still.height - 16 / 9) > 0.05)
  throw new Error(
    `the episode still on a phone is ${still.width}×${still.height}, not 16:9`
  )
await page.setViewportSize({ width: 1920, height: 1080 })
step("item pages on a phone")

// ---- Live TV -----------------------------------------------------------------------------------
// The fake provider (e2e/fake-iptv.mjs): Alpha (CORS), Bravo (no CORS), Charlie (a redirect without CORS), Delta (needs
// its user agent), Echo (a 20 s slate). The guide covers Alpha, Bravo and Charlie. Everything plays through StroopwafelCast's
// proxy: the browser never asks the provider for anything.
const IPTV = process.env.IPTV
const toProvider = []
ctx.on(
  "request",
  (r) => /localhost:519[23]\//.test(r.url()) && toProvider.push(r.url())
)
const providerRequests = async (reset = false) =>
  (await fetch(`${IPTV}/_requests${reset ? "?reset=1" : ""}`)).json()
// Live TV and Radio are only in the sidebar once there's something to watch or listen to.
const sidebarItem = (name) =>
  page.locator('[data-sidebar="menu-button"]', { hasText: name })
const navigation = await (
  await page.request.get(BASE + "/api/navigation")
).json()
if (navigation.liveTv || navigation.radio)
  throw new Error(`navigation before any source: ${JSON.stringify(navigation)}`)
await page.goto(BASE + "/admin?tab=livetv")
await page.getByRole("link", { name: "Films", exact: true }).waitFor()
if (
  (await sidebarItem("Live TV").count()) ||
  (await sidebarItem("Radio").count())
)
  throw new Error(
    "Live TV or Radio in the sidebar without channels or stations"
  )
await page.getByRole("button", { name: "Add", exact: true }).click()
await page.getByRole("menuitem", { name: "M3U playlist" }).click()
const liveDialog = page.getByRole("dialog")
await liveDialog.getByLabel("Name").fill("Test TV")
await liveDialog.getByLabel("URL or file").fill(`${IPTV}/playlist.m3u`)
await liveDialog
  .getByTestId("source-check")
  .filter({ hasText: "5 channels · names 1 guide" })
  .waitFor()
await shot("20-livetv-add")
await liveDialog.getByRole("button", { name: "Add", exact: true }).click()
await liveDialog.waitFor({ state: "detached" })
const suggested = page.getByTestId("suggested-guides")
await suggested.getByRole("button", { name: "Add", exact: true }).click()
await suggested.waitFor({ state: "detached" })
const liveApi = async (path) => (await page.request.get(BASE + path)).json()
for (let i = 0; ; i++) {
  const sources = await liveApi("/api/livetv/sources")
  if (!sources.refreshing && sources.guides[0]?.programmeCount > 0) break
  if (i > 150)
    throw new Error(`live TV sources didn't load: ${JSON.stringify(sources)}`)
  await page.waitForTimeout(200)
}
const adminChannels = page.getByTestId("admin-channels")
const adminRow = (name) =>
  adminChannels.getByRole("row").filter({ hasText: name })
await adminRow("Alpha")
  .getByTestId("guide-picker")
  .filter({ hasText: "tvg-id" })
  .waitFor()
await sidebarItem("Live TV").waitFor()
await page.waitForTimeout(300)
await shot("21-livetv-admin")
step(
  "live TV: playlist checked and added, suggested guide added, channels mapped by tvg-id"
)

const liveChannels = await liveApi("/api/livetv/channels")
const ch = Object.fromEntries(liveChannels.map((c) => [c.name, c]))
if (liveChannels.length !== 5 || !ch.Alpha.now || ch.Delta.hasGuide)
  throw new Error(
    `unexpected channels: ${JSON.stringify(liveChannels.map((c) => [c.name, c.number, !!c.now]))}`
  )
if (!ch.Alpha.now.hasImage || ch.Bravo.now.hasImage)
  throw new Error("only Alpha's programmes have pictures in the fake guide")
await page.goto(BASE + "/live-tv")
await page.getByTestId("channel-list").getByText(ch.Alpha.now.title).waitFor()
await page.waitForTimeout(300)
await shot("22-livetv-channels")
await page.getByRole("tab", { name: "Guide" }).click()
await page.getByTestId("now-line").waitFor()
await page
  .getByTestId("guide-programme")
  .filter({ hasText: ch.Alpha.now.title })
  .first()
  .click()
const details = page.getByTestId("programme-details")
await details.getByText("all about testing").waitFor()
await details.locator("img[srcset]").first().waitFor()
await page.waitForFunction(() =>
  [
    ...document.querySelectorAll("[data-testid=programme-details] img[srcset]"),
  ].some((i) => i.complete && i.naturalWidth > 0)
)
await page.waitForTimeout(300)
await shot("23-livetv-guide")
await page.keyboard.press("Escape")
await page.getByRole("button", { name: "Later" }).click()
step(
  "live TV: channels with now/next, the guide with its now-line and a programme with its picture"
)

// Home: "On now" for the channels with a guide, the programme's picture where the guide has one.
await page.goto(BASE + "/")
const onNow = page.getByTestId("on-now")
await onNow.first().waitFor()
if ((await onNow.count()) !== 3)
  throw new Error(`On now shows ${await onNow.count()} channels, not 3`)
await onNow.filter({ hasText: ch.Alpha.now.title }).waitFor()
await page.waitForFunction(() =>
  [...document.querySelectorAll("[data-testid=on-now] img[srcset]")].some(
    (i) => i.complete && i.naturalWidth > 0
  )
)
await page.waitForTimeout(300)
await shot("29-home-on-now")
await onNow.filter({ hasText: ch.Alpha.now.title }).click()
await page.waitForURL(`**/live/${ch.Alpha.id}`)
step("home: On now, opening a channel")

// Alpha plays through hls.js.
const live = page.locator("video")
const liveAttr = (name) => live.getAttribute(name)
// A page load isn't a click: Chrome may refuse to start a channel opened by URL (whether depends on what the tab did
// before; against the image it did), and the player offers its Play button, which is pressed here as a viewer would.
const playingChannel = async (name, on = page) => {
  const deadline = Date.now() + 30_000
  for (;;) {
    const state = await on.evaluate((id) => {
      const v = document.querySelector("video")
      if (
        v?.dataset.channel === id &&
        v.currentTime > 0.5 &&
        v.videoWidth > 0 &&
        !v.paused
      )
        return "playing"
      return document.querySelector("[data-testid=tap-to-play]")
        ? "tap"
        : "waiting"
    }, ch[name].id)
    if (state === "playing") return
    if (state === "tap") await on.getByTestId("tap-to-play").click()
    if (Date.now() > deadline) throw new Error(`${name} isn't playing`)
    await on.waitForTimeout(200)
  }
}
await playingChannel("Alpha")
if ((await liveAttr("data-engine")) !== "hls.js")
  throw new Error(`engine: ${await liveAttr("data-engine")}`)
await page.mouse.move(600, 400)
await page
  .getByTestId("live-now")
  .filter({ hasText: ch.Alpha.now.title })
  .waitFor()
await shot("24-livetv-player")
const theVideo = await live.elementHandle()

// ↑ is the next channel, on the same <video>. Bravo has no CORS, Charlie redirects without CORS (like jmp2.uk), Delta
// needs its user agent: none of it matters through the proxy. Echo is a 20 s slate that loops.
await page.keyboard.press("ArrowUp")
await playingChannel("Bravo")
if (!(await theVideo.evaluate((v) => v === document.querySelector("video"))))
  throw new Error("changing channel replaced the <video> element")
await page.keyboard.press("ArrowUp")
await playingChannel("Charlie")
await page.keyboard.press("ArrowUp")
await playingChannel("Delta")
await page.keyboard.press("ArrowUp")
await playingChannel("Echo")
await page.getByTestId("live-not-live").waitFor()
await page.waitForFunction(
  () => document.querySelector("video").currentTime > 17,
  null,
  { timeout: 30_000 }
)
await page.waitForFunction(
  () => document.querySelector("video").currentTime < 8,
  null,
  { timeout: 15_000 }
)
step("live TV: every channel plays through the proxy; Echo's slate loops")

// Two devices on one channel: one upstream stream. Each segment is fetched from the provider once, the master not
// again, and only by StroopwafelCast.
await page.goto(BASE + `/live/${ch.Alpha.id}`)
await playingChannel("Alpha")
await providerRequests(true)
const secondDevice = await browser.newContext({
  viewport: { width: 1280, height: 720 },
  colorScheme: "dark",
  userAgent: "SecondDevice/1.0 (like Chrome)",
  storageState: await ctx.storageState(),
})
secondDevice.on(
  "request",
  (r) => /localhost:519[23]\//.test(r.url()) && toProvider.push(r.url())
)
const secondPage = await secondDevice.newPage()
await secondPage.goto(BASE + `/live/${ch.Alpha.id}`)
await playingChannel("Alpha", secondPage)
await page.waitForTimeout(8000)
const shared = (await providerRequests(true)).filter((r) =>
  r.path.startsWith("/alpha/")
)
const perPath = {}
for (const r of shared) perPath[r.path] = (perPath[r.path] ?? 0) + 1
const twice = Object.entries(perPath).filter(
  ([path, n]) => path.endsWith(".ts") && n > 1
)
if (twice.length)
  throw new Error(`segments fetched more than once: ${JSON.stringify(twice)}`)
if (perPath["/alpha/master.m3u8"])
  throw new Error(
    "the second device made StroopwafelCast fetch the master again"
  )
if ((perPath["/alpha/media.m3u8"] ?? 0) > 12)
  throw new Error(
    `the playlist was reloaded ${perPath["/alpha/media.m3u8"]} times in 8 s by two devices`
  )
const agents = [...new Set(shared.map((r) => r.ua))]
if (!/^StroopwafelCast\/\d[\w.-]* \( https:\/\/stroopwafelcast\.org \)$/.test(agents.join()))
  throw new Error(`the provider saw these clients: ${agents.join(", ")}`)
const streams = await liveApi("/api/livetv/streams")
const alphaStream = streams.find((s) => s.channelId === ch.Alpha.id)
if (alphaStream?.viewers !== 2)
  throw new Error(`streams: ${JSON.stringify(streams)}`)
await secondDevice.close()
step(
  `live TV: two devices on Alpha share one stream (${shared.length} provider requests in 8 s)`
)

// The mini guide: g opens it, ↓ and Enter tune. Digits tune by number.
await page.keyboard.press("g")
await page.getByTestId("mini-guide").waitFor()
await page.waitForTimeout(200)
await shot("25-livetv-mini-guide")
await page.keyboard.press("ArrowDown")
await page.keyboard.press("Enter")
await page.getByTestId("mini-guide").waitFor({ state: "detached" })
await playingChannel("Bravo")
await page.keyboard.press(ch.Alpha.number)
await page.getByTestId("live-digits").waitFor()
await playingChannel("Alpha")
step("live TV: mini guide and number keys tune")

// Volume is kept across a reload (the same storage as the film player).
await page.keyboard.press("-")
await page.keyboard.press("-")
await page.reload()
await playingChannel("Alpha")
const liveVolume = await live.evaluate((v) => v.volume)
if (Math.abs(liveVolume - 0.8) > 0.01)
  throw new Error(`the volume wasn't kept across a reload: ${liveVolume}`)
await page.keyboard.press("+")
await page.keyboard.press("+")

// The admin sees what streams now.
await page.goto(BASE + "/admin?tab=livetv")
await adminRow("Alpha")
  .getByTestId("channel-watching")
  .filter({ hasText: "device" })
  .waitFor({ timeout: 15_000 })
await page.getByTestId("live-streams").waitFor()
await shot("21b-livetv-admin-streaming")
step("live TV: admin shows the channel streaming")

// Charlie is like Pluto through jmp2.uk: where Pluto's own player would show ads, the stream shows Pluto's filler.
// StroopwafelCast marks those breaks and the player says so while one is on screen (and not otherwise).
await page.goto(BASE + `/live/${ch.Charlie.id}`)
await playingChannel("Charlie")
const adBreak = page.getByTestId("live-ad-break")
await adBreak.waitFor({ timeout: 30_000 })
await page.waitForTimeout(300)
await shot("21c-livetv-ad-break")
await adBreak.waitFor({ state: "detached", timeout: 30_000 })
step("live TV: a provider's ad break filler is marked as an ad break")

// A phone: the channel list, the guide, home, admin and the player fit.
await page.setViewportSize({ width: 390, height: 844 })
for (const [name, path, text] of [
  ["26-livetv-channels-phone", "/live-tv", ch.Alpha.name],
  ["27-livetv-guide-phone", "/live-tv?view=guide", ch.Alpha.name],
  ["30-home-phone", "/", "On now"],
  ["31-admin-phone", "/admin", "Administration"],
  ["32-admin-livetv-phone", "/admin?tab=livetv", "Alpha"],
]) {
  await page.goto(BASE + path)
  await page.getByText(text).first().waitFor()
  await page.waitForTimeout(300)
  await shot(name)
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - window.innerWidth
  )
  if (overflow > 0) throw new Error(`${name}: ${overflow}px wider than a phone`)
}
// More tabs than a phone is wide: the row scrolls sideways (the page doesn't), and the open tab is in view.
await page.goto(BASE + "/admin?tab=import")
await page.getByRole("tab", { name: "Import" }).waitFor()
await page.waitForTimeout(100)
const tabsFit = await page.evaluate(() => {
  const list = document.querySelector("[data-slot=tabs-list]")
  const open = list
    .querySelector("[aria-selected=true]")
    .getBoundingClientRect()
  return {
    ok:
      open.left >= 0 &&
      open.right <= window.innerWidth &&
      document.documentElement.scrollWidth <= window.innerWidth,
    open: [open.left, open.right],
    page: document.documentElement.scrollWidth,
  }
})
if (!tabsFit.ok)
  throw new Error(
    `the open admin tab isn't in view on a phone, or the page is wider than it: ${JSON.stringify(tabsFit)}`
  )
await shot("31b-admin-import-phone")
await page.goto(BASE + `/live/${ch.Alpha.id}`)
await playingChannel("Alpha")
await page.mouse.move(100, 300)
await shot("28-livetv-player-phone")
const liveOverflow = await page.evaluate(
  () => document.documentElement.scrollWidth - window.innerWidth
)
if (liveOverflow > 0)
  throw new Error(`the live player is ${liveOverflow}px wider than a phone`)
await page.setViewportSize({ width: 1920, height: 1080 })
await page.goto(BASE + "/")
step("live TV on a phone")

// The admin's order: Echo dragged to the top with the keyboard (Space on its handle, ↑ per row, Space).
{
  await sidebarItem("Administration").click()
  await page.getByRole("tab", { name: "Live TV" }).click()
  const names = await adminChannels
    .locator("tbody tr")
    .evaluateAll((rows) => rows.map((r) => r.textContent ?? ""))
  const echoAt = names.findIndex((n) => n.includes("Echo"))
  // dnd-kit listens for the arrows a tick after Space picks the row up, and measures between moves: a person's pace.
  await adminRow("Echo").getByTestId("drag-handle").focus()
  await page.keyboard.press("Space")
  await page.waitForTimeout(150)
  for (let i = 0; i < echoAt; i++) {
    await page.keyboard.press("ArrowUp")
    await page.waitForTimeout(100)
  }
  await page.keyboard.press("Space")
  for (
    let i = 0;
    (await liveApi("/api/livetv/channels"))[0].name !== "Echo";
    i++
  ) {
    if (i > 50)
      throw new Error("dragging Echo to the top didn't reorder the channels")
    await page.waitForTimeout(100)
  }
  await page.goto(BASE + "/live-tv")
  const firstRow = page
    .getByTestId("channel-list")
    .getByRole("listitem")
    .first()
  await firstRow.filter({ hasText: "Echo" }).waitFor()
  step(
    "live TV: the admin drags a channel to the top, everyone sees that order"
  )

  // Favourites: two starred, the Favourites group shows just them, and channel up stays in it.
  await page.getByRole("button", { name: "Add Bravo to favourites" }).click()
  await page.getByRole("button", { name: "Add Delta to favourites" }).click()
  await page
    .getByRole("button", { name: "Remove Delta from favourites" })
    .waitFor()
  await page.getByRole("combobox", { name: "Group" }).click()
  await page.getByRole("option", { name: "Favourites" }).click()
  const favourites = page.getByTestId("channel-list").getByRole("listitem")
  await page.waitForFunction(
    () =>
      document.querySelectorAll("[data-testid=channel-list] li").length === 2
  )
  await shot("22b-livetv-favourites")
  await favourites.filter({ hasText: "Bravo" }).getByRole("link").click()
  await page
    .getByTestId("live-channel-name")
    .filter({ hasText: "Bravo" })
    .waitFor()
  await page.keyboard.press("ArrowUp")
  await page
    .getByTestId("live-channel-name")
    .filter({ hasText: "Delta" })
    .waitFor()
  await page.keyboard.press("ArrowUp")
  await page
    .getByTestId("live-channel-name")
    .filter({ hasText: "Bravo" })
    .waitFor()
  if (new URL(page.url()).searchParams.get("group") !== ":favorites")
    throw new Error(`zapping lost the group: ${page.url()}`)
  await page.goto(BASE + "/admin?tab=livetv")
  await page.getByRole("button", { name: "Reset the order" }).click()
  for (
    let i = 0;
    (await liveApi("/api/livetv/channels"))[0].name === "Echo";
    i++
  ) {
    if (i > 50) throw new Error("Reset the order didn't")
    await page.waitForTimeout(100)
  }
  await page.goto(BASE + "/")
  step(
    "live TV: favourites per user, their group, channel up stays in it; order reset"
  )
}

// Touch: a tap never pauses. It shows the controls (which hide again after a few seconds) or hides them, like
// YouTube on a phone. Both players.
const touch = await browser.newContext({
  viewport: { width: 390, height: 844 },
  hasTouch: true,
  isMobile: true,
  colorScheme: "dark",
  storageState: await ctx.storageState(),
})
const phone = await touch.newPage()
const backShown = () =>
  phone.getByRole("button", { name: "Back", exact: true }).isVisible()
const tapPicture = () =>
  phone.locator("video").tap({ position: { x: 195, y: 300 } })
const expectTaps = async (what) => {
  await phone.waitForTimeout(3500) // playing untouched: the controls hide
  if (await backShown()) throw new Error(`${what}: the controls didn't hide`)
  await tapPicture()
  await phone.waitForTimeout(300)
  if (!(await backShown()))
    throw new Error(`${what}: a tap didn't show the controls`)
  await tapPicture()
  await phone.waitForTimeout(300)
  if (await backShown())
    throw new Error(`${what}: a second tap didn't hide the controls`)
  if (await phone.locator("video").evaluate((v) => v.paused))
    throw new Error(`${what}: a tap paused the video`)
  await tapPicture()
  await phone.waitForTimeout(3500)
  if (await backShown())
    throw new Error(`${what}: the controls didn't hide after a tap`)
}
await phone.goto(BASE + `/live/${ch.Alpha.id}`)
await playingChannel("Alpha", phone)
await expectTaps("live player")
await phone.goto(filmPlayerUrl)
await phone.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return v && v.currentTime > 0.5 && !v.paused
  },
  null,
  { timeout: 30_000 }
)
await expectTaps("film player")
await touch.close()
if (toProvider.length)
  throw new Error(`the browser asked the provider: ${toProvider[0]}`)
step("touch: taps show and hide the controls and never pause")

// ---- Converted playlist channels ------------------------------------------------------------------------------------
// A second playlist with the provider's limit of one channel at a time: Foxtrot sends raw MPEG-TS behind a link without
// .ts (found out on its first play), Golf is interlaced MPEG-2 behind a .ts link, Hotel's master only has HEVC + AC-3,
// India is HEVC with nothing that says so (this Chromium can't decode it: the player asks for it converted).
convertingChannels = true
await page.goto(BASE + "/admin?tab=livetv")
await page.getByRole("button", { name: "Add", exact: true }).click()
await page.getByRole("menuitem", { name: "M3U playlist" }).click()
const moreDialog = page.getByRole("dialog")
await moreDialog.getByLabel("Name").fill("More TV")
await moreDialog.getByLabel("URL or file").fill(`${IPTV}/more.m3u`)
await moreDialog
  .getByTestId("source-check")
  .filter({ hasText: "4 channels" })
  .waitFor()
await moreDialog.getByLabel("Channels at once").fill("1")
await page.waitForTimeout(200)
await shot("31-livetv-limit")
await moreDialog.getByRole("button", { name: "Add", exact: true }).click()
await moreDialog.waitFor({ state: "detached" })
for (let i = 0; ; i++) {
  const channels = await liveApi("/api/livetv/channels")
  if (channels.some((c) => c.name === "India")) {
    Object.assign(
      ch,
      Object.fromEntries(
        channels
          .filter((c) => ["Foxtrot", "Golf", "Hotel", "India"].includes(c.name))
          .map((c) => [c.name, c])
      )
    )
    break
  }
  if (i > 100) throw new Error("the second playlist's channels didn't load")
  await page.waitForTimeout(200)
}
if (ch.Foxtrot.kind !== "Hls" || ch.Golf.kind !== "Ts")
  throw new Error(`kinds: Foxtrot ${ch.Foxtrot.kind}, Golf ${ch.Golf.kind}`)
await adminRow("Golf").getByText("MPEG-TS").waitFor()
step("live TV: a playlist with a connection limit; a .ts link is MPEG-TS")

const conversionOf = async (name) =>
  (await liveApi("/api/livetv/streams")).find((s) => s.channelName === name)
    ?.conversion
// Foxtrot: tried as HLS, the proxy finds MPEG-TS and the player asks again; copied into our own HLS, rewindable.
await page.goto(BASE + `/live/${ch.Foxtrot.id}`)
await playingChannel("Foxtrot")
const foxtrotKind = (await liveApi("/api/livetv/channels")).find(
  (c) => c.name === "Foxtrot"
).kind
if (foxtrotKind !== "Ts") throw new Error(`Foxtrot is still ${foxtrotKind}`)
if ((await conversionOf("Foxtrot")) !== "H.264 320×180 copied")
  throw new Error(`Foxtrot: ${await conversionOf("Foxtrot")}`)
await page.mouse.move(600, 400)
await page.getByRole("button", { name: "Back 10 seconds" }).waitFor()
step(
  "live TV: raw MPEG-TS found out on its first play, copied into our own HLS with a rewind window"
)

// One channel at a time: another device can't start Golf while Foxtrot is watched…
const limitDevice = await browser.newContext({
  viewport: { width: 1280, height: 720 },
  colorScheme: "dark",
  userAgent: "LimitDevice/1.0 (like Chrome)",
  storageState: await ctx.storageState(),
})
limitDevice.on(
  "request",
  (r) => /localhost:519[23]\//.test(r.url()) && toProvider.push(r.url())
)
const limitPage = await limitDevice.newPage()
await limitPage.goto(BASE + `/live/${ch.Golf.id}`)
await limitPage.getByText("allows one channel at a time").waitFor()
await limitPage.waitForTimeout(300)
await limitPage.screenshot({ path: `${OUT}/32-livetv-limit-busy.png` })
await limitDevice.close()
// …but this device zapping to Golf takes the connection along. Golf is transcoded (interlaced MPEG-2).
await page.goto(BASE + `/live/${ch.Golf.id}`)
await playingChannel("Golf")
if (!/^MPEG-2 320×180i → H\.264/.test((await conversionOf("Golf")) ?? ""))
  throw new Error(`Golf: ${await conversionOf("Golf")}`)
step(
  "live TV: another device is refused at the limit, zapping takes the connection along; MPEG-2 transcoded"
)

// Hotel: the master names only HEVC + AC-3, so it's converted; India says nothing, fails to decode here and is asked for
// converted by the player. Both are remembered, and the admin can turn it off again.
await page.goto(BASE + `/live/${ch.Hotel.id}`)
await playingChannel("Hotel")
if (!/^HEVC 320×180 → H\.264/.test((await conversionOf("Hotel")) ?? ""))
  throw new Error(`Hotel: ${await conversionOf("Hotel")}`)
await page.goto(BASE + `/live/${ch.India.id}`)
await playingChannel("India")
if (!/^HEVC 320×180 → H\.264/.test((await conversionOf("India")) ?? ""))
  throw new Error(`India: ${await conversionOf("India")}`)
await page.mouse.move(600, 400)
await page.waitForTimeout(300)
await shot("33-livetv-converted")
await page.goto(BASE + "/admin?tab=livetv")
await adminRow("Hotel").getByTestId("channel-converted").waitFor()
await adminRow("India").getByTestId("channel-converted").click()
await adminRow("India")
  .getByTestId("channel-converted")
  .waitFor({ state: "detached" })
if (
  !(await liveApi("/api/livetv/admin/channels")).find((c) => c.name === "Hotel")
    .convert
)
  throw new Error("Hotel isn't marked converted")
convertingChannels = false
step(
  "live TV: HEVC-only HLS converted (by its master, or after the browser couldn't decode it); the admin undoes one"
)

// ---- Xtream Codes -------------------------------------------------------------------------------------------------
// An account at the fake provider: its M3U link pasted into Server fills in the login, the account is checked as it's
// typed, and its channels, groups and guide come from the provider's API. Playing builds the stream URL server-side.
await page.goto(BASE + "/admin?tab=livetv")
await page.getByRole("button", { name: "Add", exact: true }).click()
await page.getByRole("menuitem", { name: "Xtream Codes" }).click()
const xtreamDialog = page.getByRole("dialog")
await xtreamDialog.getByLabel("Name", { exact: true }).fill("Xtream TV")
await xtreamDialog
  .getByLabel("Server", { exact: true })
  .fill(`${IPTV}/get.php?username=e2e&password=secret&type=m3u_plus`)
if (
  (await xtreamDialog.getByLabel("Username", { exact: true }).inputValue()) !==
  "e2e"
)
  throw new Error("pasting the M3U link didn't fill in the username")
await xtreamDialog
  .getByTestId("source-check")
  .filter({ hasText: "2 connections · 3 channels in 2 groups" })
  .waitFor()
await page.waitForTimeout(200)
await shot("34-livetv-xtream")
await xtreamDialog.getByRole("button", { name: "Add", exact: true }).click()
await xtreamDialog.waitFor({ state: "detached" })
for (let i = 0; ; i++) {
  const sources = await liveApi("/api/livetv/sources")
  const guide = sources.guides.find((g) => g.name === "Provider · Xtream TV")
  if (!sources.refreshing && guide?.programmeCount > 0) break
  if (i > 150)
    throw new Error(
      `the Xtream account didn't load: ${JSON.stringify(sources)}`
    )
  await page.waitForTimeout(200)
}
const xtreamChannels = (await liveApi("/api/livetv/channels")).filter((c) =>
  ["Kilo", "Lima", "Mike"].includes(c.name)
)
Object.assign(ch, Object.fromEntries(xtreamChannels.map((c) => [c.name, c])))
if (
  xtreamChannels.length !== 3 ||
  ch.Kilo.group !== "News" ||
  !/^Kilo News/.test(ch.Kilo.now?.title ?? "")
)
  throw new Error(
    `Xtream channels: ${JSON.stringify(xtreamChannels.map((c) => [c.name, c.group, c.now?.title]))}`
  )
await page.reload()
const providerGuide = page
  .getByRole("region", { name: "Guides" })
  .getByRole("row")
  .filter({ hasText: "Provider · Xtream TV" })
await providerGuide.getByText("From the provider").waitFor()
if (await providerGuide.getByRole("button", { name: /Edit|Remove/ }).count())
  throw new Error("the provider's guide can be edited or removed on its own")
await providerRequests(true)
await page.goto(BASE + `/live/${ch.Kilo.id}`)
await playingChannel("Kilo")
if (
  !(await providerRequests()).some(
    (r) => r.path === "/live/e2e/secret/501.m3u8"
  )
)
  throw new Error("Kilo wasn't played from the account's stream URL")
step(
  "live TV: an Xtream account (M3U link pasted, checked, its guide along), a channel plays"
)

// ---- TV tuners --------------------------------------------------------------------------------------------------
// A simulated two-tuner stick (scripts/e2e.sh → e2e/make-dvb.mjs): 578 MHz carries Een and Twee (HEVC, numbers 1 and 2)
// with an encrypted channel and a radio station; Drie on 626 MHz, Vier on 690 MHz; the guide comes from the broadcast.
await page.goto(BASE + "/admin?tab=livetv")
await page.getByRole("button", { name: "Add", exact: true }).click()
await page.getByRole("menuitem", { name: "TV tuner" }).click()
const tunerDialog = page.getByRole("dialog")
await tunerDialog.getByRole("radio", { name: /Simulated tuner/ }).waitFor()
await tunerDialog.getByText("2 tuners · antenna").waitFor()
await page.waitForTimeout(200)
await shot("40-tuner-add")
await tunerDialog.getByLabel("Name").fill("Antenne")
await tunerDialog.getByRole("button", { name: "Add and scan" }).click()
const scanned = tunerDialog.getByTestId("tv-scan-done")
await scanned.waitFor({ timeout: 60_000 })
const tvScanText = await scanned.innerText()
if (
  tvScanText !==
  "4 channels · 1 encrypted channel skipped · 1 radio station skipped"
)
  throw new Error(`TV scan summary: ${tvScanText}`)
// Nothing is added until someone picks; the picks survive a reload.
if ((await liveApi("/api/livetv/channels")).some((c) => c.source === "Tuner"))
  throw new Error("the scan added channels by itself")
await tunerDialog.getByTestId("scan-item").filter({ hasText: "Drie" }).click()
await page.reload()
await tunerDialog.getByRole("button", { name: "Add 1 channel" }).waitFor()
await tunerDialog
  .getByRole("button", { name: "Select all", exact: true })
  .click()
await page.waitForTimeout(200)
await shot("41-tuner-scanned")
await tunerDialog.getByRole("button", { name: "Add 4 channels" }).click()
await tunerDialog.waitFor({ state: "detached" })
for (let i = 0; ; i++) {
  const sources = await liveApi("/api/livetv/sources")
  const air = sources.guides.find((g) => g.kind === "OverTheAir")
  if (air?.programmeCount >= 4 && !air.refreshing) break
  if (i > 300)
    throw new Error(`no guide from the air: ${JSON.stringify(sources.guides)}`)
  await page.waitForTimeout(200)
}
await adminRow("Een")
  .getByTestId("channel-source")
  .getByText("Antenne")
  .waitFor()
await page.reload()
await page.getByText("From the broadcast").waitFor()
await page.waitForTimeout(300)
await shot("42-tuner-admin")
const tunerChannels = (await liveApi("/api/livetv/channels")).filter(
  (c) => c.source === "Tuner"
)
Object.assign(ch, Object.fromEntries(tunerChannels.map((c) => [c.name, c])))
if (
  tunerChannels.map((c) => `${c.number} ${c.name}`).join(", ") !==
    "1 Een, 2 Twee, 3 Drie, 4 Vier" ||
  ch.Een.now?.title !== "Journaal" ||
  ch.Drie.now?.title !== "Regionieuws"
)
  throw new Error(
    `tuner channels: ${JSON.stringify(tunerChannels.map((c) => [c.number, c.name, c.now?.title]))}`
  )
step(
  "tuner: added, scanned (4 channels, encrypted and radio skipped), guide from the air"
)

// Een plays (HEVC from the air, converted), with pause and rewind over its window.
await page.goto(BASE + `/live/${ch.Een.id}`)
await playingChannel("Een")
await page.mouse.move(600, 400)
await page.getByTestId("live-now").filter({ hasText: "Journaal" }).waitFor()
// The simulated 578 MHz gives 27 dB C/N: four bars after the channel's name.
await page.locator("[data-testid=signal-bars][data-bars='4']").waitFor()
await page.getByRole("button", { name: "Back 10 seconds" }).waitFor()
// Let the window grow past 10 s (2 s segments), then go back 10 s.
await page.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return v && v.currentTime > 16
  },
  null,
  { timeout: 40_000 }
)
const beforeRewind = await live.evaluate((v) => v.currentTime)
await page.mouse.move(600, 420)
await page.getByRole("button", { name: "Back 10 seconds" }).click()
await page.waitForFunction(
  (t) => {
    const v = document.querySelector("video")
    return v && v.currentTime < t - 8 && !v.paused && v.readyState >= 3
  },
  beforeRewind,
  { timeout: 15_000 }
)
await page.getByTestId("live-behind").waitFor()
await page.getByTestId("seek-bar").waitFor()
await page.waitForTimeout(300)
await shot("43-tuner-rewind")
await page.mouse.move(610, 400)
await page.getByTestId("live-edge").click()
await page.getByTestId("live-behind").waitFor({ state: "detached" })
// A pause keeps the stream; playing again carries on.
await live.evaluate((v) => v.pause())
await page.waitForTimeout(4000)
await live.evaluate((v) => v.play())
await playingChannel("Een")
step(
  "tuner: Een plays converted with four signal bars; back 10 s, live again, pause and play"
)

// Een's teletext has subtitles, in the colours of the speakers; C turns them off and on.
await page.mouse.move(600, 410)
await page.getByRole("button", { name: "Subtitles" }).click()
await page.getByRole("menuitemradio", { name: "Dutch" }).click()
const liveCue = page
  .getByTestId("subtitle-cue")
  .filter({ hasText: /^Dit is seconde \d+\.\s*Tot de vierde\.$/ })
await liveCue.locator("span.text-yellow-300").waitFor({ timeout: 15_000 })
await shot("43-tuner-subtitles")
const subtitlesKept = () =>
  page.evaluate(() => localStorage.getItem("stroopwafelcast.live.subtitles"))
await page.keyboard.press("c")
await liveCue.waitFor({ state: "detached", timeout: 1000 })
if ((await subtitlesKept()) !== "off")
  throw new Error("C didn't turn the live subtitles off")
// On again, also for the next time someone watches.
await page.keyboard.press("c")
await liveCue.waitFor({ timeout: 15_000 })
await page.reload()
await playingChannel("Een")
await liveCue.waitFor({ timeout: 15_000 })
await page.keyboard.press("c")
await liveCue.waitFor({ state: "detached", timeout: 1000 })
step("tuner: subtitles from teletext, with C, and still on after a reload")

// Recording (M13): Record in the live player holds Een's conversion; the Recordings view shows it; Stop keeps what's
// there, and the recording plays like a film. Nothing kept free: CI runners have under the default 10 GB.
const recorder = await liveApi("/api/admin/recorder")
const keepNothingFree = await page.request.put(BASE + "/api/admin/recorder", {
  headers: { "X-StroopwafelCast-Request": "1" },
  data: {
    folder: recorder.folder,
    paddingBeforeMinutes: recorder.paddingBeforeMinutes,
    paddingAfterMinutes: recorder.paddingAfterMinutes,
    policy: recorder.policy,
    minFreeGb: 0,
    format: recorder.format,
  },
})
if (!keepNothingFree.ok())
  throw new Error(`recorder settings: ${await keepNothingFree.text()}`)
await page.mouse.move(600, 400)
await page.getByRole("button", { name: "Record: Journaal" }).click()
await page
  .getByRole("button", {
    name: /^Stop recording: Journaal|^Cancel recording: Journaal/,
  })
  .waitFor({ state: "attached" })
await page.goto(BASE + "/live-tv?view=recordings")
const scheduledRecordings = page.getByTestId("scheduled-recordings")
for (
  let i = 0;
  !(await scheduledRecordings
    .getByText("Recording", { exact: true })
    .isVisible());
  i++
) {
  if (i > 20) throw new Error("the recording didn't start")
  await page.waitForTimeout(1000)
  await page.reload()
  await scheduledRecordings.waitFor()
}
await page.waitForTimeout(6000)
await shot("43a-recording")
await page.getByRole("button", { name: "Stop recording Journaal" }).click()
await page
  .getByRole("heading", { name: "Recorded" })
  .waitFor({ timeout: 60_000 })
await page.waitForTimeout(300)
await shot("43b-recorded")
const recorded = await liveApi("/api/recordings?state=Recorded")
if (
  recorded.length !== 1 ||
  recorded[0].status !== "Done" ||
  !recorded[0].itemId
)
  throw new Error(`recorded: ${JSON.stringify(recorded)}`)
await page.getByRole("link", { name: "Play Journaal" }).click()
await page.waitForURL(/\/play\//)
const tapRecording = page.getByTestId("tap-to-play")
if (await tapRecording.isVisible().catch(() => false))
  await tapRecording.click()
await page.waitForFunction(
  () => (document.querySelector("video")?.currentTime ?? 0) > 1,
  null,
  { timeout: 30_000 }
)

// A series: Record series on De film in the guide schedules it, the Recordings view lists it, and stopping it takes
// what it scheduled (an airing on now records on: it's stopped by hand). De film starts 20 minutes after the simulated
// guide does, so in a run that gets here just before midnight it's on tomorrow's page of the guide.
await page.goto(BASE + "/live-tv?view=guide")
const deFilm = page
  .getByTestId("guide-programme")
  .filter({ hasText: "De film" })
  .first()
const deFilmToday = await deFilm
  .waitFor({ timeout: 10_000 })
  .then(() => true)
  .catch(() => false)
if (!deFilmToday) await page.goto(BASE + "/live-tv?view=guide&day=1")
await deFilm.click()
await page
  .getByTestId("series-button")
  .filter({ hasText: "Record series" })
  .click()
await page
  .getByTestId("series-button")
  .filter({ hasText: "Stop series" })
  .waitFor()
await page.keyboard.press("Escape")
await page.goto(BASE + "/live-tv?view=recordings")
await page.getByTestId("series-rules").getByText("De film").waitFor()
await shot("43c-series")
const series = await liveApi("/api/recordings/rules")
if (series.length !== 1 || series[0].scheduled !== 1)
  throw new Error(`series: ${JSON.stringify(series)}`)
await page.getByRole("button", { name: "Stop the series De film" }).click()
await page
  .getByRole("alertdialog")
  .getByRole("button", { name: "Stop series" })
  .click()
await page.getByTestId("series-rules").waitFor({ state: "detached" })
for (const r of await liveApi("/api/recordings?state=Scheduled")) {
  if (r.status !== "Recording")
    throw new Error(`the series' recording stayed: ${JSON.stringify(r)}`)
  await page.request.post(BASE + `/api/recordings/${r.id}/stop`, {
    headers: { "X-StroopwafelCast-Request": "1" },
  })
}
await page.goto(BASE + `/live/${ch.Een.id}`)
await playingChannel("Een")
step(
  "recording: from the live player, recording now, stopped, plays like a film; a series made and stopped"
)

// Another device on Een shares the one conversion; Twee shares the tuner (same frequency).
const otherDevice = await browser.newContext({
  storageState: await ctx.storageState(),
  userAgent: "StroopwafelCast e2e, another device",
})
const other = await otherDevice.newPage()
await other.goto(BASE + `/live/${ch.Een.id}`)
await playingChannel("Een", other)
let tunerStreams = await liveApi("/api/livetv/streams")
const een = tunerStreams.find((s) => s.channelName === "Een")
if (
  !een ||
  een.viewers !== 2 ||
  een.source !== "Tuner" ||
  !/→ H\.264/.test(een.conversion)
)
  throw new Error(`Een's stream: ${JSON.stringify(tunerStreams)}`)
await other.goto(BASE + `/live/${ch.Twee.id}`)
await playingChannel("Twee", other)
// Twee's page 888 isn't a subtitle page, so it has no Subtitles button.
await other.waitForTimeout(3000)
await other.mouse.move(600, 400)
await other.getByRole("button", { name: "Guide" }).waitFor()
if (await other.getByRole("button", { name: "Subtitles" }).count())
  throw new Error("Twee has a Subtitles button")
const tunerStates = (await liveApi("/api/livetv/sources")).tuners[0].tuners
if (tunerStates.filter((t) => t.state === "Watching").length !== 1)
  throw new Error(
    `Een and Twee should share a tuner: ${JSON.stringify(tunerStates)}`
  )
// A third device on Drie takes the second tuner; a fourth wanting Vier finds none free and is told so.
const thirdDevice = await browser.newContext({
  storageState: await ctx.storageState(),
  userAgent: "StroopwafelCast e2e, a third device",
})
const third = await thirdDevice.newPage()
await third.goto(BASE + `/live/${ch.Drie.id}`)
await playingChannel("Drie", third)
await page.goto(BASE + "/admin?tab=livetv")
await page
  .getByTestId("tuner-states")
  .filter({ hasText: "Tuner 2: watching" })
  .waitFor()
await page.waitForTimeout(300)
await shot("44-tuner-states")
const fourthDevice = await browser.newContext({
  storageState: await ctx.storageState(),
  userAgent: "StroopwafelCast e2e, a fourth device",
})
const fourth = await fourthDevice.newPage()
await fourth.goto(BASE + `/live/${ch.Vier.id}`)
await fourth.getByText("All tuners are in use.").waitFor({ timeout: 20_000 })
await fourth.screenshot({ path: `${OUT}/45-tuner-busy.png` })
// The third device leaves (the page goes away, which tells the server): Drie gives up its tuner, and Vier plays on
// "Try again".
await third.goto("about:blank")
await third.waitForTimeout(500) // its leave is a keepalive request; closing the context at once would cancel it
await third.close()
await thirdDevice.close()
// Everyone left Drie: it stops within seconds (without the leave it would linger for minutes).
for (let i = 0; ; i++) {
  tunerStreams = await liveApi("/api/livetv/streams")
  if (!tunerStreams.some((s) => s.channelName === "Drie")) break
  if (i > 100)
    throw new Error(`Drie still streams: ${JSON.stringify(tunerStreams)}`)
  await page.waitForTimeout(200)
}
await fourth.getByRole("button", { name: "Try again" }).click()
await playingChannel("Vier", fourth)
await fourthDevice.close()
await otherDevice.close()
step(
  "tuner: viewers share, one tuner per frequency, all tuners busy is said, leaving frees a tuner"
)

// ---- Radio -------------------------------------------------------------------------------------
// Internet radio from the fake provider: Zulu FM (an Icecast-style MP3 with song titles) and Yankee (a PLS link to it),
// played in the bar at the bottom of every page through StroopwafelCast (the browser never asks the provider).
const radioAudio = () =>
  page.evaluate(() => {
    const a = document.querySelector("[data-testid=radio-audio]")
    return a ? { paused: a.paused, time: a.currentTime } : null
  })
const radioPlaying = async (after = 0) => {
  await page.waitForFunction(
    (after) => {
      const a = document.querySelector("[data-testid=radio-audio]")
      return a && !a.paused && a.currentTime > after + 1
    },
    after,
    { timeout: 30000 }
  )
  return (await radioAudio()).time
}
await page.goto(BASE + "/admin?tab=radio")
if (await sidebarItem("Radio").count())
  throw new Error("Radio in the sidebar without stations")
await page.getByRole("button", { name: "Add", exact: true }).click()
await page.getByRole("menuitem", { name: "M3U playlist" }).click()
const radioDialog = page.getByRole("dialog")
await radioDialog.getByLabel("Name").fill("Test radio")
await radioDialog.getByLabel("URL or file").fill(`${IPTV}/radio.m3u`)
await radioDialog
  .getByTestId("source-check")
  .filter({ hasText: "2 stations" })
  .waitFor()
await radioDialog.getByRole("button", { name: "Add", exact: true }).click()
await radioDialog.waitFor({ state: "detached" })
await page
  .getByTestId("admin-stations")
  .getByRole("row")
  .filter({ hasText: "Zulu FM" })
  .waitFor()
await sidebarItem("Radio").waitFor()
await shot("23-radio-admin")
step(
  "radio: a playlist of internet radio becomes stations; Radio joins the sidebar"
)

// A station gets another name and logo, goes back to its own, and is deleted and restored.
const stationTable = page.getByTestId("admin-stations")
const editDialog = page.getByRole("dialog")
await page.getByRole("button", { name: "Edit Zulu FM" }).click()
await editDialog.getByLabel("Name").fill("Renamed FM")
await editDialog.getByTestId("channel-logo-file").setInputFiles({
  name: "logo.png",
  mimeType: "image/png",
  buffer: Buffer.from(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==",
    "base64"
  ),
})
await editDialog.getByRole("button", { name: "Save" }).click()
await editDialog.waitFor({ state: "detached" })
await page.getByRole("button", { name: "Edit Renamed FM" }).click()
await editDialog.getByLabel("Name").fill("")
await editDialog.getByRole("button", { name: "Reset logo" }).click()
await editDialog.getByRole("button", { name: "Save" }).click()
await editDialog.waitFor({ state: "detached" })
await page.getByRole("button", { name: "Delete Zulu FM" }).click()
await page.getByText("1 deleted · Restore").click()
await page.getByRole("button", { name: "Restore Zulu FM" }).click()
await stationTable.getByText("Zulu FM", { exact: true }).waitFor()
await page.getByTestId("deleted-channels").waitFor({ state: "detached" })
step("radio: a station is renamed, given a logo, reset, deleted and restored")

await sidebarItem("Radio").click()
await page.getByTestId("radio-station").filter({ hasText: "Zulu FM" }).click()
const radioBar = page.getByTestId("radio-bar")
await radioBar
  .getByTestId("radio-bar-now")
  .filter({ hasText: /Zulu Artist \d+ - Song \d+/ })
  .waitFor({ timeout: 30000 })
let radioTime = await radioPlaying()
await shot("24-radio-playing")
step("radio: Zulu FM plays in the bar with its song titles")

// It keeps playing while browsing, and the admin sees it.
await page.getByRole("link", { name: "Films", exact: true }).click()
await page
  .getByRole("link", { name: /Big Buck/ })
  .first()
  .waitFor()
radioTime = await radioPlaying(radioTime)
await sidebarItem("Administration").click()
await page.getByRole("tab", { name: "Radio" }).click()
await page.getByTestId("radio-streams").waitFor()
radioTime = await radioPlaying(radioTime)
step("radio: keeps playing while browsing; the admin sees it playing")

// Another station (a PLS link to the same stream); pause and play.
await sidebarItem("Radio").click()
await page.getByTestId("radio-station").filter({ hasText: "Yankee" }).click()
await radioBar
  .getByTestId("radio-bar-station")
  .filter({ hasText: "Yankee" })
  .waitFor()
radioTime = await radioPlaying(0)
await radioBar
  .getByTestId("radio-bar-now")
  .filter({ hasText: /Zulu Artist \d+ - Song \d+/ })
  .waitFor()
await radioBar.getByTestId("radio-bar-toggle").click()
await page.waitForFunction(
  () => document.querySelector("[data-testid=radio-audio]")?.paused
)
await radioBar.getByTestId("radio-bar-toggle").click()
radioTime = await radioPlaying(radioTime - 1)
await radioBar.getByRole("button", { name: "Pause" }).waitFor()
await page.setViewportSize({ width: 390, height: 844 })
await page.waitForTimeout(300)
await shot("25-radio-phone")
await page.setViewportSize({ width: 1920, height: 1080 })
step("radio: another station (a PLS link), pause and play, phone width")

// The sleep timer: set and cleared here (the server is told); in a second context with a clock the test controls (it
// runs normally until fast-forwarded), 15 minutes later the radio stops by itself.
{
  const sleepRequest = page.waitForRequest(
    (r) =>
      r.url().endsWith("/api/radio/sleep") && r.postDataJSON()?.seconds === 900
  )
  await radioBar.getByTestId("radio-sleep").click()
  await page.getByRole("menuitemradio", { name: "15 minutes" }).click()
  await sleepRequest
  await radioBar.getByTestId("radio-sleep").filter({ hasText: "15m" }).waitFor()
  await radioBar.getByTestId("radio-sleep").click()
  await page.getByRole("menuitemradio", { name: "Off" }).click()
  await page.waitForFunction(
    () => !document.querySelector("[data-testid=radio-sleep]")?.textContent
  )

  const sleepCtx = await browser.newContext({
    viewport: { width: 1280, height: 800 },
    colorScheme: "dark",
    storageState: await ctx.storageState(),
  })
  await sleepCtx.clock.install()
  const sleeper = await sleepCtx.newPage()
  await sleeper.goto(BASE + "/radio")
  await sleeper
    .getByTestId("radio-station")
    .filter({ hasText: "Zulu FM" })
    .click()
  await sleeper.waitForFunction(
    () =>
      document.querySelector("[data-testid=radio-audio]")?.currentTime > 0.5,
    null,
    { timeout: 30000 }
  )
  await sleeper.getByTestId("radio-sleep").click()
  await sleeper.getByRole("menuitemradio", { name: "15 minutes" }).click()
  await sleeper.getByTestId("radio-sleep").filter({ hasText: "15m" }).waitFor()
  await sleeper.clock.fastForward("15:05")
  await sleeper
    .getByTestId("radio-bar")
    .waitFor({ state: "detached", timeout: 10000 })
  await sleepCtx.close()
  step("radio: the sleep timer stops the radio")
}

// A starred station goes to the Favourites section at the top of Radio (in the app: Yankee keeps playing).
await sidebarItem("Radio").click()
await page.getByTestId("radio-station").filter({ hasText: "Zulu FM" }).hover()
await page.getByRole("button", { name: "Add Zulu FM to favourites" }).click()
await page
  .getByRole("region", { name: "Favourites" })
  .getByTestId("radio-station")
  .filter({ hasText: "Zulu FM" })
  .waitFor()
step("radio: a starred station is at the top")

// A film starting stops the radio.
await page.getByRole("link", { name: "Films", exact: true }).click()
await page
  .getByRole("link", { name: /Big Buck/ })
  .first()
  .click()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
await page.getByRole("button", { name: "Play", exact: true }).click()
await page.getByTestId("player").waitFor()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.5
)
const afterFilm = await radioAudio()
if (afterFilm && !afterFilm.paused)
  throw new Error("the radio kept playing under a film")
await page.goBack()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
if (await radioBar.count())
  throw new Error("the radio bar is still there after a film")
step("radio: a film starting stops the radio")

// A radio tuner: the simulated RTL-SDR (FM as real I/Q through StroopwafelCast's demodulator and RDS; DAB+ 11C clean, 12C weak).
await sidebarItem("Administration").click()
await page.getByRole("tab", { name: "Radio" }).click()
await page.getByRole("button", { name: "Add", exact: true }).click()
await page.getByRole("menuitem", { name: "RTL-SDR stick" }).click()
const tunerAdd = page.getByRole("dialog")
await tunerAdd.getByRole("radio", { name: /Simulated RTL-SDR/ }).waitFor()
await shot("26-radio-tuner-add")
const tunerNext = () => tunerAdd.getByRole("button", { name: "Next" }).click()
await tunerNext()
await tunerAdd.getByRole("radio", { name: /^DAB\+ and FM/ }).waitFor()
await tunerNext()
await tunerAdd.getByRole("radio", { name: /Dipole/ }).click()
await tunerNext()
// The live signal while placing the antenna: 98.9–104.4 MHz are equally strong here, 11C beats 12C.
const meter = tunerAdd.getByTestId("antenna-meter")
await meter.getByText(/^FM 1?\d\d\.\d$/).waitFor({ timeout: 60000 })
await meter.getByText("DAB+ 11C").waitFor({ timeout: 60000 })
await meter.getByText("DAB+ 12C").waitFor()
await shot("26b-radio-antenna")
await tunerAdd.getByRole("button", { name: "Scan for stations" }).click()
await tunerAdd.getByTestId("radio-scan").waitFor()
await page.waitForTimeout(1500)
await shot("27-radio-tuner-scanning")
await tunerAdd.getByTestId("radio-scan-done").waitFor({ timeout: 180000 })
const scanText = await tunerAdd.getByTestId("radio-scan-done").innerText()
// 12C is weak (SNR 6 dB): its station is in the list as one on FM.
if (!/^5 stations: FM 4, DAB\+ 3 \(2 on both\)/.test(scanText))
  throw new Error(`radio scan summary: ${scanText}`)
// Nothing is ticked, so nothing is added until someone picks.
if (!(await tunerAdd.getByRole("button", { name: /^Add/ }).isDisabled()))
  throw new Error("the scan ticked stations by itself")
// The list is complete now; the logos come in until the progress is gone.
await tunerAdd
  .getByTestId("radio-scan")
  .waitFor({ state: "detached", timeout: 120000 })
await tunerAdd.getByRole("button", { name: "Select all of DAB+" }).click()
await tunerAdd.getByRole("button", { name: "Add 3 stations" }).waitFor()
await tunerAdd.getByRole("button", { name: "Select all", exact: true }).click()
await shot("28-radio-tuner-done")
await tunerAdd.getByRole("button", { name: "Add 5 stations" }).click()
await tunerAdd.waitFor({ state: "detached" })
const stationRow = (name) =>
  page.getByTestId("admin-stations").getByRole("row").filter({ hasText: name })
// 12C comes in weak (SNR 6 dB): two bars on its badge.
await stationRow("NPO Radio 1")
  .filter({ hasText: "DAB+ 12C" })
  .locator("[data-testid=signal-bars][data-bars='2']")
  .waitFor()
await stationRow("NPO Radio 1").filter({ hasText: "98.9 MHz" }).waitFor()
step(
  "radio tuner: antenna placed with a live signal, scanned, FM and DAB+ merged into one station each (5 stations, 2 on both), and picked"
)

// The DAB+ stations have the logos their slideshow sent; Regio FM (FM only) has its initials.
await sidebarItem("Radio").click()
for (const name of ["Qmusic", "Sky Radio", "Alleen DAB", "NPO Radio 1"])
  await page
    .getByTestId("radio-station")
    .filter({ hasText: name })
    .locator("img")
    .waitFor()
if (
  (await page
    .getByTestId("radio-station")
    .filter({ hasText: "REGIO FM" })
    .locator("img")
    .count()) !== 0
)
  throw new Error("an FM-only station with a logo")
await shot("29-radio-logos")
step("radio tuner: DAB+ stations show the logos from their slideshow")

// Qmusic plays from DAB+ 11C with its text and slide; Regio FM from FM through StroopwafelCast's demodulator, with RadioText.
const qmusicTile = page
  .getByTestId("radio-station")
  .filter({ hasText: "Qmusic" })
  .filter({ hasText: "DAB+" })
await qmusicTile.click()
// While it tunes in, a spinner over its darkened logo; gone once it plays.
await qmusicTile.getByTestId("radio-tuning").waitFor({ timeout: 5000 })
await shot("29-radio-tuning")
await radioBar
  .getByTestId("radio-bar-now")
  .filter({ hasText: "Doe Maar - Smoorverliefd" })
  .waitFor({ timeout: 60000 })
await radioBar.locator("img").waitFor()
radioTime = await radioPlaying(0)
await qmusicTile.getByTestId("radio-tuning").waitFor({ state: "detached" })
// 11C's SNR in make-radio.mjs (10 dB): three bars in the bar.
await radioBar
  .locator("[data-testid=signal-bars][data-bars='3']")
  .waitFor({ timeout: 15000 })
await shot("30-radio-dab")
step("radio tuner: Qmusic plays from DAB+ with its text and slide")
await page.getByTestId("radio-station").filter({ hasText: "REGIO FM" }).click()
await radioBar
  .getByTestId("radio-bar-station")
  .filter({ hasText: "REGIO FM" })
  .waitFor()
await radioBar
  .getByTestId("radio-bar-now")
  .filter({ hasText: "Regio nieuws" })
  .waitFor({ timeout: 60000 })
radioTime = await radioPlaying(0)
// FM from our own modulator, without noise: a clean signal.
await radioBar
  .locator("[data-testid=signal-bars][data-bars='4']")
  .waitFor({ timeout: 15000 })
step(
  "radio tuner: Regio FM plays from FM (the DAB+ window gave the stick up), with its RadioText"
)
await radioBar.getByTestId("radio-bar-close").click()
await radioBar.waitFor({ state: "detached" })

// ---- Music -------------------------------------------------------------------------------------
// A Music library (scripts/e2e.sh: an album with a cover, a single, an untagged Kerst folder, a playlist file): albums,
// an album's page, playing in the bar with the next song when one ends, the radio stopped by it, a playlist saved from
// the queue and the folder's playlist, a phone's Now playing.
{
  await page.goto(BASE + "/admin")
  await page.getByRole("tab", { name: "Libraries" }).click()
  await page.getByRole("button", { name: "Add", exact: true }).click()
  await page.getByRole("menuitem", { name: "Music" }).click()
  const dialog = page.getByRole("dialog")
  await dialog.getByLabel("Name", { exact: true }).fill("Music")
  await dialog.getByLabel("Folder", { exact: true }).fill(`${MEDIA}/Music`)
  await dialog.getByText(/^\d+ items?$/).waitFor()
  await dialog.getByRole("button", { name: "Add library", exact: true }).click()
  await dialog.waitFor({ state: "detached" })
  await waitForScans()
  const music = (
    await (await page.request.get(BASE + "/api/libraries")).json()
  ).find((l) => l.type === "Music")
  if (music.counts.tracks !== 7 || music.counts.albums !== 3)
    throw new Error(`music library counts: ${JSON.stringify(music.counts)}`)
  step(
    "music: a Music library made of tags and folders (album, single, collection)"
  )

  // Start the radio first: music starting stops it.
  await page.goto(BASE + "/radio")
  await page.getByTestId("radio-station").first().click()
  await radioBar.waitFor()

  await page.goto(`${BASE}/libraries/${music.id}`)
  await page.getByTestId("album-card").first().waitFor()
  const albumTitles = await page.getByTestId("album-card").allInnerTexts()
  for (const [title, by] of [
    ["First Album", "Test Band"],
    ["Single Song", "Test Band"],
    ["Kerst", "Various Artists"],
  ])
    if (!albumTitles.some((t) => t.includes(title) && t.includes(by)))
      throw new Error(`albums: ${JSON.stringify(albumTitles)}`)
  await shot("70-music-albums")
  await page
    .getByTestId("album-card")
    .filter({ hasText: "First Album" })
    .click()
  await page
    .getByTestId("album-title")
    .filter({ hasText: "First Album" })
    .waitFor()
  await page.getByTestId("album-play").click()
  const musicBar = page.getByTestId("music-bar")
  await musicBar.waitFor()
  await radioBar.waitFor({ state: "detached" })
  await page.waitForFunction(
    () => document.querySelector('[data-testid="music-audio"]').currentTime > 1
  )
  await shot("71-music-album-playing")
  step("music: an album plays in the bar (and the radio stopped)")
  // A 4 s song ends and the next one starts by itself.
  await page
    .getByTestId("music-bar-title-desktop")
    .filter({ hasText: "Two" })
    .waitFor({ timeout: 15000 })
  await page.waitForFunction(
    () =>
      document.querySelector('[data-testid="music-audio"]').currentTime > 0.5
  )
  step("music: the next song starts when one ends")

  // The queue, saved as a playlist; the music folder's playlist file.
  await page.getByTestId("music-queue").click()
  await page.getByTestId("music-queue-list").waitFor()
  await shot("72-music-queue")
  await page.getByTestId("queue-save").click()
  await page.getByRole("textbox", { name: "Name" }).fill("E2E mix")
  await page.getByTestId("playlist-save").click()
  await page
    .getByTestId("playlist-title")
    .filter({ hasText: "E2E mix" })
    .waitFor()
  if ((await page.getByTestId("track-row").count()) !== 3)
    throw new Error("the saved queue isn't the album's three songs")
  await page.goto(BASE + "/music/playlists")
  await page
    .getByTestId("playlist-card")
    .filter({ hasText: "Mix" })
    .first()
    .waitFor()
  const cards = await page.getByTestId("playlist-card").allInnerTexts()
  if (
    !cards.some((c) => c.includes("E2E mix")) ||
    !cards.some(
      (c) =>
        c.startsWith("Mix") &&
        c.includes("Music folder") &&
        c.includes("2 songs")
    )
  )
    throw new Error(`playlists: ${JSON.stringify(cards)}`)
  await shot("73-music-playlists")
  step("music: the queue saved as a playlist, the folder's .m3u a playlist too")

  // A phone: the bar opens Now playing.
  const phone = await browser.newContext({
    viewport: { width: 390, height: 844 },
    isMobile: true,
    hasTouch: true,
    colorScheme: "dark",
  })
  await phone.addCookies(await ctx.cookies())
  const phonePage = await phone.newPage()
  await phonePage.goto(`${BASE}/libraries/${music.id}`)
  await phonePage
    .getByTestId("album-card")
    .filter({ hasText: "First Album" })
    .tap()
  await phonePage.getByTestId("album-play").tap()
  await phonePage.getByTestId("music-bar-open").tap()
  await phonePage.getByTestId("now-playing").waitFor()
  await phonePage.waitForTimeout(500)
  await phonePage.screenshot({ path: `${OUT}/74-music-phone-now-playing.png` })
  // Lyrics: the .lrc next to each song, its lines following the song; a tap plays from that line.
  await phonePage.getByTestId("now-playing-lyrics").tap()
  const lyricLines = phonePage.getByTestId("lyrics-lines").getByRole("button")
  await lyricLines.nth(2).waitFor()
  if ((await lyricLines.count()) !== 3)
    throw new Error(`lyrics: ${await lyricLines.allTextContents()}`)
  await lyricLines.nth(2).tap()
  await phonePage.waitForFunction(
    () =>
      document.querySelector("[aria-current=true]")?.textContent ===
      "Third line",
    null,
    { timeout: 3000 }
  )
  await phonePage.screenshot({ path: `${OUT}/75-music-phone-lyrics.png` })
  await phone.close()
  step("music: a phone's Now playing, and lyrics from a .lrc")

  await musicBar.getByTestId("music-bar-close").click()
  await musicBar.waitFor({ state: "detached" })
}

// The kitchen sink is a development page: the image's production build (E2E_IMAGE) doesn't have it.
const DEV_PAGES = !process.env.E2E_IMAGE
if (DEV_PAGES) {
  await page.goto(BASE + "/dev/kitchen-sink")
  await page.getByTestId("density-table").waitFor()
  await page.waitForTimeout(300)
  step("kitchen sink")
  await shot("06-kitchen-table")
  const density = await page.evaluate(() => {
    const box = document.querySelector("[data-testid=density-table]")
    const r = box.getBoundingClientRect()
    const rows = [...box.querySelectorAll("tbody tr")]
    const visible = rows.filter((row) => {
      const b = row.getBoundingClientRect()
      return (
        b.top >= r.top && b.bottom <= Math.min(r.bottom, window.innerHeight)
      )
    })
    return {
      rowHeight: rows[0].getBoundingClientRect().height,
      visibleRows: visible.length,
      headerHeight: box.querySelector("thead tr").getBoundingClientRect()
        .height,
    }
  })
  step(`density: ${JSON.stringify(density)}`)
  for (const id of ["media", "buttons", "forms", "overlays", "feedback"]) {
    await page.evaluate(
      (id) => document.getElementById(id).scrollIntoView(),
      id
    )
    await page.waitForTimeout(150)
    await shot(`07-kitchen-${id}`)
  }
  // Open a dropdown to check the overlay look
  await page.evaluate(() =>
    document.getElementById("overlays").scrollIntoView()
  )
  await page.getByRole("button", { name: "Dropdown" }).click()
  await page.waitForTimeout(200)
  await shot("08-kitchen-dropdown")
  await page.keyboard.press("Escape")
}

// Command palette: search, and Enter opens the best match.
await page.keyboard.press("Control+k")
const searchInput = page.getByPlaceholder(/^Search movies, shows/)
await searchInput.waitFor()
await page.waitForTimeout(150)
await shot("09-command")
await searchInput.fill("big")
await page.getByRole("option", { name: /Big Buck Bunny/ }).waitFor()
await page.waitForTimeout(150)
await shot("09d-search")
await page.keyboard.press("Enter")
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
step("search: big, Enter opens the movie")

// Collapsed sidebar + light theme (on Home in the image)
const themePageReady = () =>
  DEV_PAGES
    ? page.getByTestId("density-table").waitFor()
    : page
        .getByRole("region", { name: /^Recently added/ })
        .first()
        .waitFor()
await page.goto(BASE + (DEV_PAGES ? "/dev/kitchen-sink" : "/"))
await themePageReady()
await page.keyboard.press("Control+b")
await page.waitForTimeout(200)
await shot("10-sidebar-collapsed")
await page.keyboard.press("Control+b")
await page.evaluate(() =>
  localStorage.setItem("stroopwafelcast.theme", "light")
)
await page.reload()
await themePageReady()
await page.evaluate(() => window.scrollTo(0, 0))
await page.waitForTimeout(200)
await shot("11-light-table")
if (DEV_PAGES) {
  await page.evaluate(() => document.getElementById("media").scrollIntoView())
  await page.waitForTimeout(150)
  await shot("12-light-media")
}
await page.evaluate(() => localStorage.setItem("stroopwafelcast.theme", "dark"))

// About, with the TMDB notice
await page.goto(BASE + "/")
await page.getByRole("button", { name: "admin" }).click()
await page.getByRole("menuitem", { name: "About" }).click()
await page.getByTestId("tmdb-notice").waitFor()
await shot("12b-about")
step("about page")

// About → Open-source licenses: the web app's packages (Vite's list here; the build's in the image) and the server's,
// each opening to its license text.
await page.getByRole("link", { name: "Open-source licenses" }).click()
await page
  .getByTestId("licenses-web")
  .getByRole("button", { name: /^react \d/ })
  .waitFor()
const serverLicenses = page.getByTestId("licenses-server")
await serverLicenses.getByRole("button", { name: /^Serilog \d/ }).click()
await serverLicenses.getByText("Apache License").first().waitFor()
await shot("12c-licenses")
step(
  "open-source licenses: the web app's and the server's packages, each with its license text"
)

// Logout → login
await page.goto(BASE + "/")
await page.getByRole("button", { name: "admin" }).click()
await page.getByRole("menuitem", { name: "Sign out" }).click()
await page.waitForURL("**/login**")
await page.waitForTimeout(150)
await shot("13-login")
await page.fill("#username", "admin")
await page.fill("#password", "wrong password")
await page.click("button[type=submit]")
await page.getByText("Invalid username or password.").waitFor()
step("wrong password rejected")
await page.fill("#password", "correct horse")
await page.click("button[type=submit]")
await page.waitForURL(BASE + "/")
step("logged back in")

// Deep link while logged out redirects to login and back
await ctx.clearCookies()
await page.goto(BASE + "/admin")
await page.waitForURL("**/login?redirect=**")
await page.fill("#username", "admin")
await page.fill("#password", "correct horse")
await page.click("button[type=submit]")
await page.waitForURL(BASE + "/admin")
step("redirect-after-login works")

// Users: the admin adds one, and every user changes their own password.
await page.goto(BASE + "/admin?tab=users")
await page.getByTestId("user-admin").waitFor()
await page.getByRole("button", { name: "Add user" }).click()
{
  const dialog = page.getByRole("dialog")
  await dialog.getByLabel("Username").fill("anna")
  await dialog.getByLabel("Password").fill("anna password")
  await dialog.getByRole("button", { name: "Add" }).click()
  await page.getByTestId("user-anna").waitFor()
  await page.getByRole("button", { name: "Actions for anna" }).click()
  await page.getByRole("menuitem", { name: "Reset password…" }).click()
  await page
    .getByRole("dialog")
    .getByLabel("New password")
    .fill("anna new password")
  await page
    .getByRole("dialog")
    .getByRole("button", { name: "Set password" })
    .click()
  await page.getByText("New password set for anna").waitFor()
  await page.getByRole("dialog").waitFor({ state: "hidden" })
  // A picture for anna: the middle square of a poster, in the table from then on.
  await page.getByRole("button", { name: "Actions for anna" }).click()
  await page.getByRole("menuitem", { name: "Edit" }).click()
  const edit = page.getByRole("dialog", { name: "Edit anna" })
  await edit
    .getByTestId("user-picture")
    .setInputFiles(`${MEDIA}/Films/Big Buck (2008)/folder.jpg`)
  await edit.getByRole("button", { name: "Save" }).click()
  await edit.waitFor({ state: "hidden" })
  await page.getByTestId("user-anna").locator("img").waitFor()
}
await shot("13b-admin-users")
step("users: an admin adds one, resets their password and gives them a picture")

// Import: watch history from a (fake) Jellyfin, signed in as its admin (an API key is under "Use an API key instead":
// a wrong one says so). John gets a new account on the way; the sign-in ends with the import.
const JELLYFIN = process.env.JELLYFIN ?? "http://localhost:5194"
const jellyfinSessions = async () =>
  (await (await fetch(JELLYFIN + "/e2e/sessions")).json()).active
await page.goto(BASE + "/admin?tab=import")
await shot("13b2-import-sources")
await page.getByRole("button", { name: /^Jellyfin or Emby/ }).click()
const jellyfinWizard = page.getByRole("dialog", {
  name: "Import from Jellyfin or Emby",
})
await jellyfinWizard
  .getByLabel("Server")
  .fill(JELLYFIN.replace("http://", "") + "/web/#/home")
await jellyfinWizard
  .getByRole("button", { name: "Use an API key instead" })
  .click()
await jellyfinWizard.getByLabel("API key").fill("wrong key")
await jellyfinWizard.getByRole("button", { name: "Connect" }).click()
await jellyfinWizard
  .getByTestId("import-connect")
  .filter({ hasText: "didn't accept the API key" })
  .waitFor()
await jellyfinWizard.getByRole("button", { name: "Sign in instead" }).click()
await jellyfinWizard.getByLabel("Username").fill("Admin")
await jellyfinWizard.getByLabel("Password").fill("wrong password")
await jellyfinWizard
  .getByRole("button", { name: "Sign in", exact: true })
  .click()
await jellyfinWizard
  .getByTestId("import-connect")
  .filter({ hasText: "didn't accept that username and password" })
  .waitFor()
await shot("13b3-import-jellyfin-sign-in")
await jellyfinWizard.getByLabel("Password").fill("e2e admin password")
await jellyfinWizard
  .getByRole("button", { name: "Sign in", exact: true })
  .click()
await jellyfinWizard
  .getByTestId("jellyfin-account")
  .filter({ hasText: "Signed in to Jellyfin as Admin" })
  .waitFor()
await jellyfinWizard.getByTestId("import-users").waitFor()
await jellyfinWizard
  .getByTestId("import-connect")
  .filter({ hasText: "E2E Jellyfin" })
  .waitFor()
if (
  !(
    await page.getByRole("combobox", { name: "Import Admin into" }).innerText()
  ).includes("admin")
)
  throw new Error("Jellyfin's Admin wasn't preselected as admin")
await page.getByRole("combobox", { name: "Import John into" }).click()
await page.getByRole("option", { name: "New account…" }).click()
{
  const dialog = page.getByRole("dialog", { name: "Add user" })
  if ((await dialog.getByLabel("Username").inputValue()) !== "John")
    throw new Error("the new account isn't named after the Jellyfin user")
  await dialog.getByLabel("Password").fill("john password")
  await dialog.getByRole("button", { name: "Add" }).click()
  await dialog.waitFor({ state: "hidden" })
}
if (
  !(
    await page.getByRole("combobox", { name: "Import John into" }).innerText()
  ).includes("John")
)
  throw new Error("John's new account wasn't chosen")
await shot("13c-import-users")
await jellyfinWizard.getByRole("button", { name: "Preview" }).click()
await jellyfinWizard.waitFor({ state: "hidden" })
const importResults = page.getByTestId("import-results")
await importResults.waitFor()
{
  const johnRow = await importResults
    .getByRole("row", { name: /^John/ })
    .innerText()
  // 5 items there: 4 matched (2 played, 1 resume point, 1 favourite), 1 not here.
  if (!/4\s+of 5\s+2\s+1\s+1\s+0\s+0\s+1/.test(johnRow.replace(/\n|\t/g, " ")))
    throw new Error(`unexpected preview for John: ${johnRow}`)
  await page
    .getByTestId("import-unmatched")
    .filter({ hasText: "Gone Film (1999)" })
    .waitFor()
}
await shot("13d-import-preview")
if ((await jellyfinSessions()) !== 1)
  throw new Error("the Jellyfin sign-in isn't active during the preview")
await page.getByRole("button", { name: "Import", exact: true }).click()
await page.getByText("Imported from E2E Jellyfin").waitFor()
await shot("13e-import-done")
// The import signed out at Jellyfin. Importing again opens the wizard at a new sign-in; the report stays on the page
// until a new preview replaces it.
for (let i = 0; (await jellyfinSessions()) !== 0; i++) {
  if (i > 50)
    throw new Error("the Jellyfin sign-in wasn't signed out after the import")
  await page.waitForTimeout(100)
}
await page
  .getByRole("button", { name: "Jellyfin or Emby", exact: true })
  .click()
await jellyfinWizard
  .getByRole("button", { name: "Sign in", exact: true })
  .waitFor()
await page.keyboard.press("Escape")
await jellyfinWizard.waitFor({ state: "hidden" })
await page.getByText("Imported from E2E Jellyfin").waitFor()
step(
  "import: signed in to Jellyfin (a wrong key and password said so), John's new account, preview, imported, signed out"
)

// John sees his own history: played, a resume point in Continue watching, a favourite.
{
  const johnCtx = await browser.newContext({
    viewport: { width: 1280, height: 720 },
    colorScheme: "dark",
  })
  const john = await johnCtx.newPage()
  await john.goto(BASE + "/login")
  await john.fill("#username", "John")
  await john.fill("#password", "john password")
  await john.click("button[type=submit]")
  await john.waitForURL(BASE + "/")
  await john
    .getByRole("region", { name: "Continue watching" })
    .getByText("The Second One")
    .waitFor()
  const home = await (await john.request.get(BASE + "/api/home")).json()
  if (home.continueWatching.length !== 1)
    throw new Error(
      `John's Continue watching: ${JSON.stringify(home.continueWatching.map((e) => e.item.title))}`
    )
  // His picture on Jellyfin is his here (the top bar shows it).
  await john.getByRole("button", { name: "John" }).locator("img").waitFor()
  await john.screenshot({ path: `${OUT}/13f-import-john-home.png` })
  const films = (
    await (await john.request.get(BASE + "/api/libraries")).json()
  ).find((l) => l.type === "Movies")
  const items = await (
    await john.request.get(BASE + `/api/items?libraryId=${films.id}`)
  ).json()
  const big = items.find((i) => i.title.startsWith("Big Buck"))
  // Second Movie, identified earlier in the walkthrough (so called otherwise by now)
  const second = items.find((i) => !i.title.startsWith("Big Buck"))
  if (!big?.played || !second?.isFavorite)
    throw new Error(
      `John's films: ${JSON.stringify(items.map((i) => [i.title, i.played, i.isFavorite]))}`
    )
  // His own password, from the top bar's menu.
  await john.getByRole("button", { name: "John" }).click()
  await john.getByRole("menuitem", { name: "Account" }).click()
  const account = john.getByRole("dialog", { name: "Account" })
  await account.getByRole("tab", { name: "Password" }).click()
  await john.getByLabel("Current password").fill("john password")
  await john
    .getByLabel("New password", { exact: true })
    .fill("john new password")
  await john.getByLabel("Confirm new password").fill("john new password")
  await john
    .getByRole("dialog")
    .getByRole("button", { name: "Change password" })
    .click()
  await john.getByText("Password changed").waitFor()
  // The Subsonic API tab next to it: an app password of his own, which signs in to the Subsonic API (no cookie needed there).
  await account.getByRole("tab", { name: "Subsonic API" }).click()
  const musicApps = john.getByTestId("music-apps")
  await musicApps.getByRole("button", { name: "Make an app password" }).click()
  const appPassword = await musicApps
    .getByRole("textbox", { name: "App password", exact: true })
    .inputValue()
  const rest = async (method, query = "") =>
    (
      await (
        await john.request.get(
          `${BASE}/rest/${method}.view?u=John&p=${encodeURIComponent(appPassword)}&v=1.16.1&c=e2e&f=json&${query}`
        )
      ).json()
    )["subsonic-response"]
  if ((await rest("ping")).status !== "ok")
    throw new Error("the app password didn't sign in to the Subsonic API")
  const albums = (await rest("getAlbumList2", "type=alphabeticalByName"))
    .albumList2.album
  if (albums.length !== 3)
    throw new Error(`Subsonic lists ${albums.length} albums, not 3`)
  // Radio too: each station has a link of its own that the app's player plays as it is (no cookie: fetch has none).
  const stations = (await rest("getInternetRadioStations"))
    .internetRadioStations.internetRadioStation
  const zulu = stations.find((s) => s.name === "Zulu FM")
  if (!zulu)
    throw new Error(`Subsonic lists no Zulu FM: ${stations.map((s) => s.name)}`)
  // One endless AAC stream, as Icecast sends: the first bytes are an ADTS frame.
  const radio = new AbortController()
  const radioResponse = await fetch(zulu.streamUrl, { signal: radio.signal })
  const radioType = radioResponse.headers.get("content-type")
  const { value: radioStart } = await radioResponse.body.getReader().read()
  radio.abort()
  if (
    radioType !== "audio/aac" ||
    !radioStart ||
    radioStart[0] !== 0xff ||
    (radioStart[1] & 0xf6) !== 0xf0
  )
    throw new Error(
      `Zulu FM's link didn't play: ${radioResponse.status} ${radioType}`
    )
  await musicApps.getByRole("button", { name: "Show" }).click()
  await john.screenshot({ path: `${OUT}/74-music-apps.png` })
  await john.keyboard.press("Escape")
  await account.waitFor({ state: "hidden" })
  step(
    "music apps: an app password from Account → Subsonic API signs in to the Subsonic API, radio included"
  )

  // Administration → Music turns music apps off: apps are refused, the radio link goes and Account leaves them out.
  // On again, the same app password works.
  const musicAppsSwitch = (checked) =>
    page.getByRole("switch", {
      name: "Subsonic API",
      checked,
      disabled: false,
    })
  await page.goto(BASE + "/admin?tab=music")
  await page
    .getByTestId("music-app-users")
    .getByRole("row", { name: /John.*e2e/ })
    .waitFor()
  await musicAppsSwitch(true).click()
  await musicAppsSwitch(false).waitFor()
  const refused = await rest("ping")
  if (refused.error?.code !== 50)
    throw new Error(`with music apps off, ping said ${JSON.stringify(refused)}`)
  const offRadio = await fetch(zulu.streamUrl)
  await offRadio.body?.cancel()
  if (offRadio.status !== 404)
    throw new Error(
      `with music apps off, Zulu FM's link answered ${offRadio.status}`
    )
  await john.reload()
  await john.getByRole("button", { name: "John" }).click()
  await john.getByRole("menuitem", { name: "Account" }).click()
  await account.getByRole("tab", { name: "Devices" }).waitFor()
  if (await account.getByRole("tab", { name: "Subsonic API" }).count())
    throw new Error("Account offers Subsonic API while music apps are off")
  await john.keyboard.press("Escape")
  await musicAppsSwitch(false).click()
  await musicAppsSwitch(true).waitFor()
  if ((await rest("ping")).status !== "ok")
    throw new Error(
      "the app password didn't sign in once music apps were on again"
    )
  step(
    "music apps: off in Administration → Music, apps are refused and Account leaves them out; on again, they sign in"
  )

  // His own display name, from Account → Profile (he still signs in as John).
  await john.getByRole("button", { name: "John" }).click()
  await john.getByRole("menuitem", { name: "Account" }).click()
  await account.getByLabel("Display name").fill("John Jansen")
  await account.getByRole("button", { name: "Save" }).click()
  await john.getByText("Profile saved").waitFor()
  await john.keyboard.press("Escape")
  await account.waitFor({ state: "hidden" })
  await john.getByRole("button", { name: "John Jansen" }).waitFor()
  await johnCtx.close()
}
// The admin sees his display name, with the username beside it.
await page.goto(BASE + "/admin?tab=users")
await page.getByTestId("user-John").getByText("John Jansen").waitFor()
await page.goto(BASE + "/admin?tab=import") // the Jellyfin report, with "Import again from … Plex"
await page.getByText("Imported from E2E Jellyfin").waitFor()
step(
  "import: John signs in to his own history (played, Continue watching, a favourite) and picture, changes his password and his display name"
)

// Import from Plex: Sign in with Plex (the fake's page approves at once and goes on to our "signed in" page, which
// closes itself), the server preselected, everyone on it (the owner, a friend, a Home member with a PIN), the rating
// option, preview, import. The sign-in ends with the import.
await page.getByRole("button", { name: "Plex", exact: true }).click()
const plexWizard = page.getByRole("dialog", { name: "Import from Plex" })
{
  const popupOpened = page.waitForEvent("popup")
  await plexWizard.getByRole("button", { name: "Sign in with Plex" }).click()
  const popup = await popupOpened
  await popup.waitForEvent("close", { timeout: 15000 })
}
await plexWizard
  .getByTestId("plex-account")
  .filter({ hasText: "Admin" })
  .waitFor()
await plexWizard.getByRole("button", { name: "Connect" }).click()
await plexWizard
  .getByTestId("import-connect")
  .filter({ hasText: "E2E Plex" })
  .waitFor()
await plexWizard.getByLabel("Kid's PIN").waitFor()
if (
  !(
    await page.getByRole("combobox", { name: "Import John into" }).innerText()
  ).includes("John")
)
  throw new Error("Plex's John wasn't preselected")
if (
  !(
    await page.getByRole("combobox", { name: "Import Kid into" }).innerText()
  ).includes("Skip")
)
  throw new Error("Plex's Kid (nobody here) wasn't skipped")
await plexWizard
  .getByRole("checkbox", { name: /Count a rating of 4 stars/ })
  .click()
await shot("13g-import-plex-users")
await plexWizard.getByRole("button", { name: "Preview" }).click()
await plexWizard.waitFor({ state: "hidden" })
{
  const johnRow = await page
    .getByTestId("import-results")
    .getByRole("row", { name: /^John/ })
    .innerText()
  // A resume point on S02E01 and Big Buck rated 5 stars (a favourite with the option), both matched by file.
  if (!/2\s+of 2\s+0\s+1\s+1\s+0\s+0\s+0/.test(johnRow.replace(/\n|\t/g, " ")))
    throw new Error(`unexpected Plex preview for John: ${johnRow}`)
}
await page.getByRole("button", { name: "Import", exact: true }).click()
await page.getByText("Imported from E2E Plex").waitFor()
await shot("13h-import-plex-done")
// The sign-in ended with the import: importing again starts with a new one.
await page.getByRole("button", { name: "Plex", exact: true }).click()
await plexWizard.getByRole("button", { name: "Sign in with Plex" }).waitFor()
await page.keyboard.press("Escape")
await plexWizard.waitFor({ state: "hidden" })
{
  const johnCtx = await browser.newContext({
    viewport: { width: 1280, height: 720 },
    colorScheme: "dark",
  })
  const john = await johnCtx.newPage()
  await john.goto(BASE + "/login")
  await john.fill("#username", "John")
  await john.fill("#password", "john new password")
  await john.click("button[type=submit]")
  await john.waitForURL(BASE + "/")
  const home = await (await john.request.get(BASE + "/api/home")).json()
  if (home.continueWatching.length !== 2)
    throw new Error(
      `John's Continue watching after Plex: ${JSON.stringify(home.continueWatching.map((e) => e.item.title))}`
    )
  const films = (
    await (await john.request.get(BASE + "/api/libraries")).json()
  ).find((l) => l.type === "Movies")
  const items = await (
    await john.request.get(BASE + `/api/items?libraryId=${films.id}`)
  ).json()
  if (!items.find((i) => i.title.startsWith("Big Buck"))?.isFavorite)
    throw new Error("Big Buck, rated 5 stars in Plex, isn't John's favourite")
  await johnCtx.close()
}
step(
  "import: Plex: signed in with Plex, John's resume point and 5-star favourite imported, the sign-in ended"
)

// The top bar's toggle collapses the sidebar to its icons on desktop (and back); on phones it opens the drawer.
// (The sidebar's edge rail is a "Toggle Sidebar" button on desktop too: this is the top bar's.)
const toggle = page.locator("header [data-sidebar=trigger]")
const sidebarState = () =>
  page
    .locator("[data-slot=sidebar][data-state]")
    .first()
    .getAttribute("data-state")
await toggle.click()
if ((await sidebarState()) !== "collapsed")
  throw new Error("the toggle didn't collapse the sidebar on desktop")
await toggle.click()
if ((await sidebarState()) !== "expanded")
  throw new Error("the toggle didn't expand the sidebar again")
await page.setViewportSize({ width: 390, height: 844 })
await toggle.click()
await page.getByRole("link", { name: "Administration" }).waitFor()
await shot("14-phone-drawer")
await page.keyboard.press("Escape")
step("sidebar toggle: collapses on desktop, opens the drawer on phones")
await page.getByRole("button", { name: /^Search/ }).click()
await page.getByPlaceholder(/^Search movies, shows/).fill("example")
await page.getByRole("option", { name: /Example Show/ }).waitFor()
await page.waitForTimeout(150)
await shot("14b-phone-search")
await page.keyboard.press("Escape")
await page.setViewportSize({ width: 1920, height: 1080 })
step("search on a phone")

// A library folder that goes away gets a warning in the sidebar, and loses it when it's back (the server checks
// folders every 2 s here; a reload refetches the list instead of waiting for the sidebar's 30 s poll).
async function sidebarWarning(name, present) {
  const icon = page
    .locator('[data-sidebar="menu-button"]', { hasText: name })
    .getByTestId("library-offline")
  for (let i = 0; i < 30; i++) {
    if ((await icon.count()) > 0 === present) return icon
    await page.waitForTimeout(500)
    if (i % 4 === 3) await page.reload()
  }
  throw new Error(
    `the offline warning for ${name} never ${present ? "appeared" : "went away"}`
  )
}
await page.goto(BASE + "/")
renameSync(`${MEDIA}/Series`, `${MEDIA}/Series-away`)
try {
  const icon = await sidebarWarning("Series", true)
  const title = await icon.getAttribute("title")
  if (!title?.startsWith("Offline"))
    throw new Error(`offline warning title: ${title}`)
  await sidebarWarning("Films", false) // only the folder that went away
  await shot("14c-library-offline")
} finally {
  renameSync(`${MEDIA}/Series-away`, `${MEDIA}/Series`)
}
await sidebarWarning("Series", false)
step("sidebar: an offline library folder gets a warning until it's back")

// A film copied into a watched folder: Administration shows the copy while it runs (the size still grows, though the
// writes are further apart than the quiet time), and the film shows up once it's done, without pressing Scan.
await page.goto(BASE + "/admin")
const filmsRow = page
  .getByRole("row")
  .filter({ has: page.getByRole("cell", { name: "Films", exact: true }) })
await filmsRow.getByLabel(/^Watched/).waitFor()
await filmsRow.getByText("2 movies").waitFor()
const film = readFileSync(`${MEDIA}/Films/Big Buck (2008)/Big Buck (2008).mkv`)
mkdirSync(`${MEDIA}/Films/Copied In (2024)`)
const copy = openSync(
  `${MEDIA}/Films/Copied In (2024)/Copied In (2024).mkv`,
  "w"
)
let written = 0
const write = (bytes) => {
  const n = Math.min(bytes, film.length - written)
  writeSync(copy, film, written, n)
  written += n
}
const copying = async () =>
  (await filmsRow.getByText(/^Copying in/).count()) > 0
try {
  const piece = Math.ceil(film.length / 40)
  write(piece)
  await page.reload() // Administration polls every 20 s while idle
  // A piece every 1.5 s until the row says so, then three more: the scan waits for them.
  for (let i = 0; !(await copying()); i++) {
    if (i === 30) throw new Error("Administration never showed the copy")
    await page.waitForTimeout(1500)
    write(piece)
  }
  await shot("14d-admin-copying-in")
  for (let i = 0; i < 3; i++) {
    await page.waitForTimeout(1500)
    write(piece)
    // A scan in progress would replace "Copying in" with its own progress.
    if (!(await copying()))
      throw new Error("the library was scanned while the copy still ran")
  }
  write(film.length)
} finally {
  closeSync(copy)
}
await filmsRow.getByText("3 movies").waitFor({ timeout: 30_000 })
step("a film copied into a watched folder shows up by itself, after the copy")

// Auto follows the connection. Slow Line (240 s of 720p noise at ~8 Mbps, AC-3 converted, so it's fed through MSE in
// parts) over Chromium's network throttled to 3 Mbps.
const slowLine = `${MEDIA}/Films/Slow Line (2015)`
mkdirSync(slowLine)
copyFileSync(`${dirname(MEDIA)}/slow-line.mkv`, `${slowLine}/.copying`) // hidden: not picked up half-copied
renameSync(`${slowLine}/.copying`, `${slowLine}/Slow Line (2015).mkv`)
await filmsRow.getByText("4 movies").waitFor({ timeout: 30_000 })
await page.getByRole("link", { name: "Films", exact: true }).click()
await page
  .getByRole("link", { name: /Slow Line/ })
  .first()
  .click()
await page.getByRole("heading", { name: "Slow Line" }).waitFor()
const slowLineId = new URL(page.url()).pathname.split("/").pop()
// Auto's own waits (a new stream settling, a full buffer before climbing, the hold after a drop) run this many times
// faster in this section: minutes of it were waiting on them (auto-quality.ts, autoTimeScale).
const AUTO_TIME_SCALE = 5
await page.evaluate(
  (scale) =>
    localStorage.setItem("stroopwafelcast.e2e.autoTimeScale", String(scale)),
  AUTO_TIME_SCALE
)
const network = await ctx.newCDPSession(page)
await network.send("Network.enable")
const throttle = (bitsPerSecond) =>
  network.send("Network.emulateNetworkConditions", {
    offline: false,
    latency: bitsPerSecond ? 20 : 0,
    downloadThroughput: bitsPerSecond ? bitsPerSecond / 8 : -1,
    uploadThroughput: -1,
  })
// The network the player remembers this device's speed for (PlaybackInfo.network: the address prefix the server sees).
const here = await page.evaluate(
  (id) =>
    fetch(`/api/items/${id}/playback`)
      .then((r) => r.json())
      .then((info) => info.network),
  slowLineId
)
// The speed-test downloads the player asks for (their sizes), per step.
const speedTests = []
page.on("request", (request) => {
  const url = new URL(request.url())
  if (url.pathname === "/api/playback/speedtest")
    speedTests.push(Number(url.searchParams.get("bytes")))
})
/** Notes the first stream the player starts (window.firstSrc); called on the item page before Play is pressed. */
const watchFirstSrc = () =>
  page.evaluate(() => {
    window.firstSrc = null
    new MutationObserver((_, observer) => {
      const src = document.querySelector("video")?.dataset.src
      if (!src) return
      window.firstSrc = src
      observer.disconnect()
    }).observe(document.body, {
      subtree: true,
      childList: true,
      attributes: true,
      attributeFilter: ["data-src"],
    })
  })
const firstSrc = async () => {
  await page.waitForFunction(() => window.firstSrc !== null, null, {
    timeout: 30_000,
  })
  return page.evaluate(() => window.firstSrc)
}
const playFromStart = () =>
  page
    .getByRole("button", { name: /^(From start|Play)$/ })
    .first()
    .click()
const remembered = () =>
  page.evaluate((here) => {
    try {
      return (
        JSON.parse(localStorage.getItem("stroopwafelcast.speeds"))[here] ?? null
      )
    } catch {
      return null
    }
  }, here)

// A film on a network this device has no speed for: a quick speed test before it starts says about 3 Mbps, so it
// starts at 480p instead of stalling at the original first. A fast speed on another network doesn't count.
await page.evaluate(
  (now) =>
    localStorage.setItem(
      "stroopwafelcast.speeds",
      JSON.stringify({ "10.9.9.0/24": { bps: 500_000_000, at: now } })
    ),
  Date.now()
)
await watchFirstSrc()
speedTests.length = 0
await throttle(3_000_000)
try {
  await playFromStart()
  await page.getByTestId("player").waitFor()
  const first = await firstSrc()
  if (!first.includes("quality=480"))
    throw new Error(`the film didn't start at 480p: ${first}`)
  const tested = speedTests.reduce((sum, bytes) => sum + bytes, 0)
  if (!speedTests.length) throw new Error("no speed test ran")
  if (tested > 1.5 * 1024 * 1024)
    throw new Error(`the speed test asked for ${tested} bytes over 3 Mbps`)
  await page.waitForFunction(
    () => {
      const v = document.querySelector("video")
      return v.videoHeight === 480 && !v.paused && v.currentTime > 1
    },
    null,
    { timeout: 60_000 }
  )
  await showControls()
  await page.getByRole("button", { name: "Quality", exact: true }).click()
  await page.getByRole("menuitemradio", { name: /^Auto · 480p/ }).waitFor()
  const started = await page.getByTestId("playback-status").innerText()
  const speed = started.match(
    /Started at 480p for this connection \(about ([\d.]+) Mbps\)\./
  )
  if (!speed) throw new Error(`the status doesn't say why: ${started}`)
  if (Number(speed[1]) < 2 || Number(speed[1]) > 4)
    throw new Error(
      `the connection was 3 Mbps, not what the status says: ${started}`
    )
  await shot("15f-player-auto-speed-test")
  await page.keyboard.press("Escape")
  const stored = await remembered()
  if (!(stored?.bps < 5_000_000))
    throw new Error(
      `the tested speed wasn't remembered for ${here}: ${JSON.stringify(stored)}`
    )
} finally {
  await throttle(0)
}
step(
  "a film on a network the device has no speed for starts at the size a quick speed test allows"
)

// The connection gets worse during a film. Unthrottled, the remembered 3 Mbps says "lower", so the speed test checks
// first: fast now, so the film starts as itself. Then the connection drops to 3 Mbps: Auto drops to 480p (2 Mbps) and
// plays on; once it's fast again Auto climbs back to the original, and once it's slow again it drops again. Those two
// switches follow the buffer, so playback never waits or jumps.
await page.goBack()
await page.getByRole("heading", { name: "Slow Line" }).waitFor()
await watchFirstSrc()
speedTests.length = 0
await playFromStart()
await page.getByTestId("player").waitFor()
{
  const first = await firstSrc()
  if (first.includes("quality="))
    throw new Error(`the film didn't start as itself: ${first}`)
  if (!speedTests.length)
    throw new Error(
      "a remembered slow speed wasn't checked before starting lower"
    )
}
await page.waitForFunction(
  () => {
    const v = document.querySelector("video")
    return v.videoHeight === 720 && !v.paused && v.currentTime > 2
  },
  null,
  { timeout: 60_000 }
)
step(
  "a remembered slow speed is checked first: on a fast connection the film starts as itself"
)
await throttle(3_000_000)
try {
  await page.waitForFunction(
    () => {
      const v = document.querySelector("video")
      return (
        v?.dataset.method === "transcode" &&
        v.dataset.src.includes("quality=480") &&
        v.videoHeight === 480 &&
        !v.paused
      )
    },
    null,
    { timeout: 90_000 }
  )
  // And it keeps up: once the 480p stream plays (its start takes a moment: a new stream, phase 2 makes that seamless),
  // it plays on without stalling.
  const switched = await videoTime()
  await page.waitForFunction(
    (t) => document.querySelector("video").currentTime > t + 1,
    switched,
    { timeout: 20_000 }
  )
  const lowered = await videoTime()
  await page.waitForTimeout(10_000)
  const played = (await videoTime()) - lowered
  if (played < 9)
    throw new Error(
      `after lowering, only ${played.toFixed(1)} s played in 10 s`
    )
  await showControls()
  await page.getByRole("button", { name: "Quality", exact: true }).click()
  await page.getByRole("menuitemradio", { name: /^Auto · 480p/ }).waitFor()
  const why = await page.getByTestId("playback-status").innerText()
  const speed = why.match(
    /Lowered to 480p for this connection \(about ([\d.]+) Mbps\)/
  )
  if (!speed) throw new Error(`the status doesn't say why: ${why}`)
  if (Number(speed[1]) < 2 || Number(speed[1]) > 4)
    throw new Error(
      `the connection was 3 Mbps, not what the status says: ${why}`
    )
  await shot("15f-player-auto-lowered")
  await page.keyboard.press("Escape")
  step("Auto lowers the quality on a slow connection instead of stalling")

  // From here on, any wait or seek is a failure: the switches follow what's buffered.
  await video.evaluate((v) => {
    window.hiccups = []
    for (const e of ["waiting", "seeking"])
      v.addEventListener(e, () =>
        window.hiccups.push(`${e} at ${v.currentTime.toFixed(1)}`)
      )
  })
  const noHiccups = async (when) => {
    const hiccups = await page.evaluate(() => window.hiccups)
    if (hiccups.length) throw new Error(`${when}: ${hiccups.join(", ")}`)
  }
  await throttle(0)
  // Up: after its hold (30 s after the drop) and 10 s of a full buffer, the original follows the 480p already buffered.
  await page.waitForFunction(
    () => {
      const v = document.querySelector("video")
      return v.dataset.method === "audio" && !v.dataset.src.includes("quality=")
    },
    null,
    { timeout: 90_000 }
  )
  await page.waitForFunction(
    () => document.querySelector("video").videoHeight === 720,
    null,
    { timeout: 60_000 }
  )
  await noHiccups("climbing back to the original")
  await showControls()
  await page.getByRole("button", { name: "Quality", exact: true }).click()
  await page.getByRole("menuitemradio", { name: /^Auto\b/ }).waitFor()
  if ((await page.getByRole("menuitemradio", { name: /^Auto · / }).count()) > 0)
    throw new Error("Auto still says it's lowered after climbing back")
  await page.keyboard.press("Escape")
  step(
    "Auto climbs back to the original when the connection allows, without a pause"
  )

  // Down again: once the buffer has drained to 8 s, 480p follows it.
  await throttle(3_000_000)
  await page.waitForFunction(
    () => document.querySelector("video").dataset.src.includes("quality=480"),
    null,
    { timeout: 90_000 }
  )
  await page.waitForFunction(
    () => document.querySelector("video").videoHeight === 480,
    null,
    { timeout: 30_000 }
  )
  const atDrop = await videoTime()
  await page.waitForTimeout(3000)
  if ((await videoTime()) - atDrop < 2.5)
    throw new Error("after dropping again, playback didn't go on")
  await noHiccups("dropping again while playing")
  // Meanwhile the player stores what it measures, for this device's next film on this network.
  await page.waitForFunction(
    (here) => {
      try {
        return (
          JSON.parse(localStorage.getItem("stroopwafelcast.speeds"))[here].bps <
          5_000_000
        )
      } catch {
        return false
      }
    },
    here,
    { timeout: 30_000 }
  )
} finally {
  await throttle(0)
}
step("Auto drops again without a pause when the buffer still holds")

// When the speed test can't run (here it answers 503), the speed last measured on this network decides, as before the
// test: Slow Line again over 3 Mbps starts at 480p, "last time". Then, fast again, it climbs to the original, where the
// device "drops" 30 % of its frames (stubbed: headless Chromium drops none): Auto steps down and doesn't climb back in
// this film.
await page.goBack()
await page.getByRole("heading", { name: "Slow Line" }).waitFor()
await watchFirstSrc()
speedTestFails = true
await page.route("**/api/playback/speedtest**", (route) =>
  route.fulfill({ status: 503 })
)
await throttle(3_000_000)
try {
  await playFromStart()
  await page.getByTestId("player").waitFor()
  const first = await firstSrc()
  if (!first.includes("quality=480"))
    throw new Error(`the film didn't start at 480p: ${first}`)
  await page.waitForFunction(
    () => {
      const v = document.querySelector("video")
      return v.videoHeight === 480 && !v.paused && v.currentTime > 1
    },
    null,
    { timeout: 60_000 }
  )
  await showControls()
  await page.getByRole("button", { name: "Quality", exact: true }).click()
  await page.getByRole("menuitemradio", { name: /^Auto · 480p/ }).waitFor()
  const started = await page.getByTestId("playback-status").innerText()
  if (
    !/Started at 480p for this connection \(about [\d.]+ Mbps last time\)/.test(
      started
    )
  )
    throw new Error(`the status doesn't say why: ${started}`)
  await page.keyboard.press("Escape")
  await page.unroute("**/api/playback/speedtest**")
  speedTestFails = false
  step(
    "when the speed test can't run, a film starts at the size the speed last measured on this network allows"
  )

  await throttle(0)
  await page.waitForFunction(
    () => {
      const v = document.querySelector("video")
      return (
        v.dataset.method === "audio" &&
        !v.dataset.src.includes("quality=") &&
        v.videoHeight === 720
      )
    },
    null,
    { timeout: 90_000 }
  )
  await page.evaluate(() => {
    const real = HTMLVideoElement.prototype.getVideoPlaybackQuality
    window.realPlaybackQuality = real
    let from = null
    HTMLVideoElement.prototype.getVideoPlaybackQuality = function () {
      const q = real.call(this)
      from ??= q.totalVideoFrames
      return {
        creationTime: q.creationTime,
        totalVideoFrames: q.totalVideoFrames,
        droppedVideoFrames:
          q.droppedVideoFrames + Math.round((q.totalVideoFrames - from) * 0.3),
        corruptedVideoFrames: 0,
      }
    }
  })
  await page.waitForFunction(
    () => {
      const v = document.querySelector("video")
      return v.dataset.src.includes("quality=480") && v.videoHeight === 480
    },
    null,
    { timeout: 60_000 }
  )
  const dropped = Date.now()
  await showControls()
  await page.getByRole("button", { name: "Quality", exact: true }).click()
  const auto = page.getByRole("menuitemradio", { name: /^Auto · 480p/ })
  await auto.waitFor()
  if (!(await auto.innerText()).includes("for this device"))
    throw new Error(
      `the menu doesn't say it's for this device: ${await auto.innerText()}`
    )
  const frames = await page.getByTestId("playback-status").innerText()
  if (
    !frames.includes(
      "Lowered to 480p: this device dropped frames at the original"
    )
  )
    throw new Error(`the status doesn't say why: ${frames}`)
  await shot("15g-player-auto-dropped-frames")
  await page.keyboard.press("Escape")
  // A connection drop would climb back after 30 s and 10 s of a full buffer (AUTO_TIME_SCALE times faster here); a
  // level the device can't play stays out.
  await page.waitForTimeout(
    Math.max(0, dropped + 45_000 / AUTO_TIME_SCALE + 3000 - Date.now())
  )
  const after = await video.evaluate((v) => v.dataset.src)
  if (!after.includes("quality=480"))
    throw new Error(
      `Auto climbed back to what the device dropped frames at: ${after}`
    )
  step(
    "Auto steps down when the device drops frames, and doesn't climb back in that film"
  )
} finally {
  await throttle(0)
  await page.evaluate(() => {
    if (window.realPlaybackQuality)
      HTMLVideoElement.prototype.getVideoPlaybackQuality =
        window.realPlaybackQuality
    localStorage.removeItem("stroopwafelcast.e2e.autoTimeScale")
  })
}

// A network this device knows, whose speed says the original fits: no speed test, the film starts as itself.
await page.goBack()
await page.getByRole("heading", { name: "Slow Line" }).waitFor()
{
  const known = await remembered()
  if (!(known?.bps > 20_000_000))
    throw new Error(
      `no fast speed remembered for ${here}: ${JSON.stringify(known)}`
    )
  await watchFirstSrc()
  speedTests.length = 0
  await playFromStart()
  await page.getByTestId("player").waitFor()
  const first = await firstSrc()
  if (first.includes("quality="))
    throw new Error(`the film didn't start as itself: ${first}`)
  if (speedTests.length)
    throw new Error(
      `a speed test ran on a known fast network: ${speedTests.join(", ")}`
    )
}
step(
  "on a network whose remembered speed fits the original, a film starts at once without a speed test"
)

// ---- Seek previews ----
// Made in the background after the scans: Second Movie (Léon by now, 120 s) has 2 thumbnails (one a minute). Hovering the seek bar shows the
// moment's thumbnail over the time, kept inside the window at the bar's end; on a phone a touch drag shows it too and
// keeps the controls up (a touch drag moves no mouse).
await throttle(0)
{
  const libraries = await (
    await page.request.get(BASE + "/api/libraries")
  ).json()
  const filmsId = libraries.find((l) => l.name === "Films").id
  const items = await (
    await page.request.get(BASE + `/api/items?libraryId=${filmsId}`)
  ).json()
  // Second Movie, identified as Léon earlier in the walkthrough.
  const second = items.find(
    (f) => f.title.startsWith("Léon") || f.title.startsWith("Second")
  )
  if (!second) throw new Error(`no Second Movie: ${items.map((f) => f.title)}`)
  const detail = await (
    await page.request.get(BASE + `/api/items/${second.id}`)
  ).json()
  const fileId = detail.files[0].id
  let info = null
  const allMade = (p) => p && p.count === p.total && !p.finer
  for (let i = 0; i < 240 && !allMade(info); i++) {
    const response = await page.request.get(
      BASE + `/api/files/${fileId}/trickplay`
    )
    info = response.status() === 200 ? await response.json() : null
    if (!allMade(info)) await page.waitForTimeout(500)
  }
  // One each 10 s once the second round is done: 12, or 13 when its sound runs a few ms past 120 s.
  if (!allMade(info) || info.interval !== 10 || ![12, 13].includes(info.total))
    throw new Error(`Second Movie's seek previews: ${JSON.stringify(info)}`)

  const openPlayer = async (p) => {
    await p.goto(`${BASE}/play/${second.id}?t=0`)
    await p.getByTestId("player").waitFor()
    if (
      await p
        .getByTestId("tap-to-play")
        .isVisible()
        .catch(() => false)
    )
      await p.getByTestId("tap-to-play").click()
    await p.waitForFunction(
      () => document.querySelector("video")?.currentTime > 0.3
    )
  }
  await openPlayer(page)
  await showControls()
  const bar = await page.getByTestId("seek-bar").boundingBox()
  await page.mouse.move(bar.x + bar.width * 0.5, bar.y + bar.height / 2)
  const preview = page.getByTestId("seek-preview")
  await preview.waitFor()
  await page.waitForTimeout(200)
  await shot("16c-seek-preview")
  await page.mouse.move(bar.x + bar.width - 1, bar.y + bar.height / 2)
  await page.waitForTimeout(100)
  const atEnd = await preview.boundingBox()
  if (atEnd.x + atEnd.width > bar.x + bar.width + 1)
    throw new Error(
      `the preview at the bar's end runs past it: ${JSON.stringify(atEnd)}`
    )
  step("seek previews: the moment's thumbnail over the seek bar, kept inside")
  // Back inside the app: the player lets its converted stream go (a page load would leave it to time out, and two
  // streams per user is the limit).
  const leave = async (p) => {
    await p.getByRole("button", { name: "Back", exact: true }).click()
    await p.waitForURL((url) => !url.pathname.startsWith("/play/"))
  }
  await leave(page)

  const phone = await browser.newContext({
    viewport: { width: 390, height: 844 },
    hasTouch: true,
    isMobile: true,
    colorScheme: "dark",
    storageState: await ctx.storageState(),
  })
  const touch = await phone.newPage()
  await openPlayer(touch)
  // A tap shows hidden controls (and hides shown ones): once they've hidden after the start, one brings them back.
  await touch.getByTestId("seek-bar").waitFor({ state: "hidden" })
  await touch.touchscreen.tap(195, 300)
  const touchBar = await touch.getByTestId("seek-bar").boundingBox()
  const cdp = await phone.newCDPSession(touch)
  const y = touchBar.y + touchBar.height / 2
  const point = (x) => [{ x, y }]
  await cdp.send("Input.dispatchTouchEvent", {
    type: "touchStart",
    touchPoints: point(touchBar.x + 20),
  })
  // Over 3 s (the controls hide after 2.5 s without activity).
  for (let i = 1; i <= 15; i++) {
    await cdp.send("Input.dispatchTouchEvent", {
      type: "touchMove",
      touchPoints: point(touchBar.x + 20 + i * 15),
    })
    await touch.waitForTimeout(200)
  }
  await touch.getByTestId("seek-preview").waitFor()
  if (!(await touch.getByTestId("seek-bar").isVisible()))
    throw new Error("the controls hid during a touch drag")
  await touch.screenshot({ path: `${OUT}/16d-seek-preview-phone.png` })
  await cdp.send("Input.dispatchTouchEvent", {
    type: "touchEnd",
    touchPoints: [],
  })
  await leave(touch)
  await phone.close()
  step(
    "seek previews on a phone: a touch drag shows them and keeps the controls up"
  )
}

// ---- Skip intro ----
// Intro Show (web/e2e/make-intros.mjs: three 2-minute episodes sharing a 16 s intro after cold opens of 2, 5 and 8 s,
// the last 20 s black) is copied into Series. After its scan the background pass finds each intro in the shared sound
// and the credits in the dark frames: Skip intro shows during the intro and jumps past it, Up next comes up at 1:40.
{
  cpSync(`${dirname(MEDIA)}/intro-show`, `${MEDIA}/Series/.intro-show`, {
    recursive: true,
  }) // hidden: not picked up half-copied
  renameSync(`${MEDIA}/Series/.intro-show`, `${MEDIA}/Series/Intro Show`)
  const libraries = await (
    await page.request.get(BASE + "/api/libraries")
  ).json()
  const seriesId = libraries.find((l) => l.name === "Series").id
  let show = null
  for (let i = 0; i < 120 && !show; i++) {
    const items = await (
      await page.request.get(BASE + `/api/items?libraryId=${seriesId}`)
    ).json()
    show = items.find((s) => s.title === "Intro Show")
    if (!show) await page.waitForTimeout(500)
  }
  if (!show) throw new Error("Intro Show wasn't scanned")
  const detail = async (id) =>
    (await page.request.get(BASE + `/api/items/${id}`)).json()
  let episodes = []
  for (let i = 0; i < 120 && episodes.length < 3; i++) {
    episodes = (await detail(show.id)).seasons[0]?.episodes ?? []
    if (episodes.length < 3) await page.waitForTimeout(500)
  }
  const second = await detail(episodes[1].id)
  const fileId = second.files[0].id
  let segments = null
  for (let i = 0; i < 240 && !segments?.complete; i++) {
    const response = await page.request.get(
      BASE + `/api/files/${fileId}/segments`
    )
    segments = response.ok() ? await response.json() : null
    if (!segments?.complete) await page.waitForTimeout(500)
  }
  // S01E02's cold open is 5 s: its intro is 5–21 s; its credits start at 100 s.
  if (
    !segments?.intro ||
    Math.abs(segments.intro.start - 5) > 1.5 ||
    Math.abs(segments.intro.end - 21) > 1.5 ||
    Math.abs((segments.credits?.start ?? 0) - 100) > 2
  )
    throw new Error(`Intro Show S01E02's segments: ${JSON.stringify(segments)}`)

  await page.goto(`${BASE}/play/${second.id}?t=6`)
  await page.getByTestId("player").waitFor()
  if (
    await page
      .getByTestId("tap-to-play")
      .isVisible()
      .catch(() => false)
  )
    await page.getByTestId("tap-to-play").click()
  const skip = page.getByTestId("skip-intro")
  await skip.waitFor({ timeout: 15000 })
  await shot("16e-skip-intro")
  await skip.click()
  await page.waitForFunction(
    (end) => document.querySelector("video")?.currentTime >= end - 0.5,
    segments.intro.end
  )
  await skip.waitFor({ state: "hidden" })
  step("skip intro: found in the sound the episodes share, and skipped")

  // S: the same from the keyboard, after going back into the intro.
  await page.keyboard.press("ArrowLeft") // 10 s back: inside it again
  await skip.waitFor()
  await page.keyboard.press("s")
  await skip.waitFor({ state: "hidden" })

  // Up next at the credits (the dark frames), before the episode's end.
  await showControls()
  const bar = await page.getByTestId("seek-bar").boundingBox()
  await page.mouse.click(bar.x + bar.width * 0.84, bar.y + bar.height / 2)
  await page.getByTestId("up-next").waitFor({ timeout: 15000 })
  if (await page.locator("video").evaluate((v) => v.ended))
    throw new Error("Up next came at the end, not at the credits")
  // Paused during the credits, the countdown waits; playing again, it counts on.
  const countdown = async () =>
    Number(await page.getByTestId("up-next-seconds").innerText())
  await page.locator("video").evaluate((v) => v.pause())
  const held = await countdown()
  await page.waitForTimeout(2500)
  if ((await countdown()) !== held)
    throw new Error(
      `Up next counted down while paused (${held} → ${await countdown()})`
    )
  await page.locator("video").evaluate((v) => v.play())
  await page.waitForFunction(
    (n) =>
      Number(
        document.querySelector('[data-testid="up-next-seconds"]')?.textContent
      ) < n,
    held,
    { timeout: 5000 }
  )
  await page.getByRole("button", { name: "Cancel" }).click()
  await page.getByRole("button", { name: "Back", exact: true }).click()
  await page.waitForURL((url) => !url.pathname.startsWith("/play/"))
  step(
    "Up next at credits found in the dark frames, its countdown waiting while paused; S skips the intro too"
  )
}

// ---- DVD menu ----
// A DVD (made by scripts/make-test-dvd.sh: a 2 s intro, a root menu with Play, Resume, Chapters, Extra and German, a
// moving chapters menu, a 12 s film with chapters at 0, 4 and 8 s) copied into Films. Play starts the film. Its Disc
// menu button opens the disc: the intro is skipped, the menu runs in the browser, its buttons lead into the film
// player and back.
await throttle(0)
{
  // "Disc" in a folder name reads as a part ("Disc 1"): the film gets a name of its own.
  const disc = `${MEDIA}/Films/Paper Planes (2020)`
  mkdirSync(disc)
  copyFileSync(`${dirname(MEDIA)}/dvd/Test Disc.iso`, `${disc}/.copying`)
  renameSync(`${disc}/.copying`, `${disc}/Paper Planes.iso`)
  const libraries = await (
    await page.request.get(BASE + "/api/libraries")
  ).json()
  const filmsId = libraries.find((l) => l.type === "Movies").id
  let film = null
  for (let i = 0; i < 120 && !film; i++) {
    const items = await (
      await page.request.get(BASE + `/api/items?libraryId=${filmsId}`)
    ).json()
    film = items.find((f) => f.title === "Paper Planes")
    if (!film) await page.waitForTimeout(500)
  }
  if (!film) throw new Error("the DVD wasn't scanned")
  step("a DVD copied into Films is a film")
  // Its film gets seek previews in the background (both rounds), shown when it plays below.
  const discFile = (
    await (await page.request.get(BASE + `/api/items/${film.id}`)).json()
  ).files[0].id
  let discPreviews = null
  const discMade = (p) => p && p.count === p.total && !p.finer
  for (let i = 0; i < 240; i++) {
    const response = await page.request.get(
      BASE + `/api/files/${discFile}/trickplay?title=1:2`
    )
    discPreviews = response.status() === 200 ? await response.json() : null
    if (discMade(discPreviews)) break
    await page.waitForTimeout(500)
  }
  if (!discMade(discPreviews) || discPreviews.interval !== 10)
    throw new Error(`the DVD's seek previews: ${JSON.stringify(discPreviews)}`)

  const menu = page.getByTestId("disc-menu")
  const cell = () => menu.getAttribute("data-cell")
  const selected = async () => Number(await menu.getAttribute("data-selected"))
  const select = async (n) => {
    for (let i = 0; i < 6 && (await selected()) !== n; i++)
      await page.keyboard.press("ArrowRight")
    if ((await selected()) !== n)
      throw new Error(
        `button ${n} couldn't be highlighted (at ${await selected()})`
      )
  }
  const atRoot = async () => {
    await page.waitForFunction(
      () =>
        document
          .querySelector('[data-testid="disc-menu"]')
          ?.getAttribute("data-cell")
          ?.startsWith("vtsm1-"),
      null,
      { timeout: 60_000 }
    )
    return cell()
  }
  const playing = async () => {
    await page.getByTestId("player").waitFor({ timeout: 60_000 })
    await page.waitForFunction(
      () => {
        const v = document.querySelector('[data-testid="player"] video')
        return v && !v.paused && v.currentTime > 0.3
      },
      null,
      { timeout: 60_000 }
    )
    return page.locator('[data-testid="player"] video').getAttribute("data-src")
  }

  await page.goto(`${BASE}/items/${film.id}`)
  await page.getByRole("button", { name: "Play", exact: true }).click()
  await page.waitForURL("**/disc/**")
  const straight = await playing()
  if (!straight.includes("title=1%3A2") || !straight.includes("start=0"))
    throw new Error(`Play didn't start the disc's film: ${straight}`)
  await page.waitForURL(`**/items/${film.id}`, { timeout: 30_000 })
  step("Play on a DVD starts its film, and the film's end leaves the disc")
  await page.getByRole("button", { name: "Play", exact: true }).click()
  await playing()
  await page.mouse.move(900, 500)
  await page.getByTestId("disc-menu-button").click()
  const root = await atRoot()
  await page.waitForTimeout(300)
  await shot("60-disc-menu")
  step(`Disc menu opens the disc's root menu (${root}), the intro skipped`)

  await select(3)
  await page.keyboard.press("Enter")
  await page.waitForFunction(
    (r) =>
      document
        .querySelector('[data-testid="disc-menu"]')
        ?.getAttribute("data-cell") !== r,
    root,
    { timeout: 30_000 }
  )
  // The chapters menu (a 2 s clip) comes straight back to itself: the browser loops it, the same element throughout.
  await page.waitForFunction(
    () =>
      document.querySelector('[data-testid="disc-menu"] video')?.loop === true,
    null,
    { timeout: 15_000 }
  )
  await page.evaluate(() => {
    document.querySelector('[data-testid="disc-menu"] video').dataset.e2e =
      "first"
  })
  await page.waitForTimeout(2600)
  const looped = await page.evaluate(() => {
    const v = document.querySelector('[data-testid="disc-menu"] video')
    return v?.dataset.e2e === "first" && !v.paused
  })
  if (!looped)
    throw new Error("the chapters menu didn't loop in place past its end")
  await shot("61-disc-chapters")
  step("the chapters menu loops in place, with no reload")
  await select(2)
  await page.keyboard.press("Enter")
  const chapter = await playing()
  if (!chapter.includes("title=1%3A2") || !/start=(3\.|4)/.test(chapter))
    throw new Error(`chapter 2 didn't play the film from 4 s: ${chapter}`)
  await shot("62-disc-film")
  step(
    "the chapters menu's second button plays the film from its second chapter"
  )
  await showControls()
  const discBar = await page.getByTestId("seek-bar").boundingBox()
  await page.mouse.move(
    discBar.x + discBar.width * 0.5,
    discBar.y + discBar.height / 2
  )
  await page.getByTestId("seek-preview").waitFor({ timeout: 5000 })
  step("the disc's film shows seek previews")

  const left = await page.evaluate(
    () => document.querySelector('[data-testid="player"] video').currentTime
  )
  await page.mouse.move(900, 500)
  await page.getByTestId("disc-menu-button").click()
  if ((await atRoot()) !== root)
    throw new Error("the Disc menu button didn't go back to the root menu")
  await select(2)
  await page.keyboard.press("Enter")
  const resumed = await playing()
  const from = Number(new URL(resumed, BASE).searchParams.get("start"))
  if (Math.abs(from - left) > 1.5)
    throw new Error(
      `Resume started at ${from}, not where the menu was opened (${left})`
    )
  step(`Disc menu, then the disc's Resume: back at ${from.toFixed(1)} s`)

  await page.mouse.move(900, 500)
  await page.getByTestId("disc-menu-button").click()
  await atRoot()
  await select(5)
  await page.keyboard.press("Enter")
  const german = await playing()
  if (!german.includes("audio=2"))
    throw new Error(`the German button didn't pick the second sound: ${german}`)
  // The film ends (12 s): its post commands bring back the root menu.
  if ((await atRoot()) !== root)
    throw new Error("the end of the film didn't return to the menu")
  step(
    "the disc's audio button plays the German track; the film's end returns to the menu"
  )

  // The disc's subtitles, drawn by the player over the picture (the test disc's boxes, low in the picture): English
  // at 5-7 s; then Dutch and Off, which leaves its forced line at 9-11 s but not its plain one at 2-4 s. Paused and
  // moved there, so the player's 5 s asks for what's been read can't race the film.
  await select(1)
  await page.keyboard.press("Enter")
  await playing()
  const video = page.locator('[data-testid="player"] video')
  await video.evaluate((v) => v.pause())
  const drawn = (y) =>
    page.evaluate((y) => {
      const c = document.querySelector('[data-testid="disc-subtitles"]')
      return c ? c.getContext("2d").getImageData(360, y, 1, 1).data[3] : -1
    }, y)
  const shows = async (time, y, what) => {
    await video.evaluate((v, t) => (v.currentTime = t), time)
    await page
      .waitForFunction(
        (y) => {
          const c = document.querySelector('[data-testid="disc-subtitles"]')
          return c?.getContext("2d").getImageData(360, y, 1, 1).data[3] > 128
        },
        y,
        { timeout: 30_000 }
      )
      .catch(() => {
        throw new Error(`${what} didn't show at ${time} s`)
      })
  }
  await pickFromMenu("Subtitles", /^English/)
  await shows(5.5, 520, "the English subtitle")
  await shot("62b-disc-subtitles")
  await pickFromMenu("Subtitles", /^Dutch/)
  await pickFromMenu("Subtitles", "Off")
  await shows(10, 520, "the Dutch forced line, with subtitles off,")
  await video.evaluate((v) => (v.currentTime = 3))
  await page.waitForTimeout(600)
  if ((await drawn(480)) > 0)
    throw new Error("with subtitles off, Dutch's plain line showed at 3 s")
  step(
    "the disc's subtitles: English drawn over the picture; off, only Dutch's forced line"
  )
  await page.mouse.move(900, 500)
  await page.getByTestId("disc-menu-button").click()
  await atRoot()

  await page.setViewportSize({ width: 390, height: 844 })
  await page.waitForTimeout(300)
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - window.innerWidth
  )
  if (overflow > 0)
    throw new Error(`61b-disc-menu-phone: ${overflow}px wider than a phone`)
  await shot("63-disc-menu-phone")
  await page.setViewportSize({ width: 1920, height: 1080 })
  await page.keyboard.press("Escape")
  await page.waitForURL(`**/items/${film.id}`)
  step("Escape leaves the disc")

  // The disc's other titles are its extras (the intro is too short): the 3 s Extra plays and its end comes back here.
  const extras = page.getByTestId("disc-extra")
  await extras.first().waitFor()
  if (
    (await extras.count()) !== 1 ||
    !/Title 3/.test(await extras.first().innerText())
  )
    throw new Error(`the disc's extras: ${await extras.allInnerTexts()}`)
  // With a picture out of it.
  await page.waitForFunction(
    () =>
      document.querySelector('[data-testid="disc-extra-picture"]')
        ?.naturalWidth > 0
  )
  await shot("64-disc-extras")
  await extras.click()
  const extra = await playing()
  if (new URL(extra, BASE).searchParams.get("title") !== "1:3")
    throw new Error(`the extra played ${extra}`)
  await page.waitForURL(`**/items/${film.id}`, { timeout: 30_000 })
  step(
    "the disc's other title is an extra on its page: it plays and comes back"
  )
}

// ---- Folder picker: the recordings folder with New folder, and on a phone ----
{
  const settings = await (
    await page.request.get(BASE + "/api/admin/recorder")
  ).json()
  const folder = settings.folder ?? settings.defaultFolder
  await page.goto(BASE + "/admin?tab=recorder")
  const field = page.getByLabel("Recordings folder")
  await page.waitForFunction(
    (f) => [...document.querySelectorAll("input")].some((i) => i.value === f),
    folder
  )
  await page.getByRole("button", { name: "Browse" }).click()
  const picker = page.getByRole("dialog", { name: "Choose a folder" })
  if ((await picker.getByLabel("Path").inputValue()) !== folder)
    throw new Error(
      `the picker opened at ${await picker.getByLabel("Path").inputValue()}`
    )
  await picker.getByRole("button", { name: "Up" }).click()
  await picker.getByRole("button", { name: "New folder" }).click()
  await picker.getByLabel("Folder name").fill("TV shows")
  await picker.getByRole("button", { name: "Make" }).click()
  const made = `${dirname(folder)}/TV shows`
  await page.waitForFunction(
    (m) =>
      document.querySelector('[role="dialog"] input[aria-label="Path"]')
        ?.value === m,
    made
  )
  if (!existsSync(made)) throw new Error(`New folder didn't make ${made}`)
  await picker.getByRole("button", { name: "Choose" }).click()
  await picker.waitFor({ state: "detached" })
  if ((await field.inputValue()) !== made)
    throw new Error(`Choose filled in ${await field.inputValue()}`)
  step("the recordings folder: Browse, up, New folder, Choose (not saved)")

  await page.setViewportSize({ width: 390, height: 844 })
  await page.getByRole("button", { name: "Browse" }).click()
  await picker.getByRole("combobox", { name: "Places" }).waitFor()
  await page.waitForTimeout(300)
  // A dialog is fixed: what runs past its edge doesn't widen the page, so its controls are measured.
  for (const [what, part] of [
    ["Path", picker.getByLabel("Path")],
    ["Places", picker.getByRole("combobox", { name: "Places" })],
    ["Choose", picker.getByRole("button", { name: "Choose" })],
  ]) {
    const box = await part.boundingBox()
    if (!box || box.x + box.width > 390)
      throw new Error(`the folder picker's ${what} runs past a phone's edge`)
  }
  await shot("65-folder-picker-phone")
  await page.keyboard.press("Escape")
  await picker.waitFor({ state: "detached" })
  await page.setViewportSize({ width: 1920, height: 1080 })
  step("the folder picker fits a phone, its places in a select")
}

// ---- System: Activity sees a film playing; Status, Tasks and Logs ------------------------------------------------
await page.setViewportSize({ width: 1920, height: 1080 })
await page.goto(`${BASE}/`)
await page.getByRole("link", { name: "Films", exact: true }).click()
await page
  .getByRole("link", { name: /Big Buck/ })
  .first()
  .click()
await page.getByRole("heading", { name: "Big Buck Bunny" }).waitFor()
const bigBuckId = new URL(page.url()).pathname.split("/").pop()
await page.goto(`${BASE}/play/${bigBuckId}?t=0`)
await page.getByTestId("player").waitFor()
// A goto isn't a click: Chrome may refuse to start it by itself.
if (
  await page
    .getByTestId("tap-to-play")
    .isVisible()
    .catch(() => false)
)
  await page.getByTestId("tap-to-play").click()
await page.waitForFunction(
  () => document.querySelector("video")?.currentTime > 0.5
)
const admin = await ctx.newPage()
await admin.goto(`${BASE}/admin?tab=activity`)
const watching = admin
  .getByTestId("activity-session")
  .filter({ hasText: "Big Buck Bunny" })
await watching.waitFor({ timeout: 20_000 })
if (!(await watching.innerText()).includes("Direct play"))
  throw new Error(
    `Activity should say Big Buck plays directly: ${await watching.innerText()}`
  )
await admin.screenshot({ path: `${OUT}/70-system-activity.png` })
// Leaving the player takes it off (its last report says it stopped).
await page.goto(`${BASE}/`)
await watching.waitFor({ state: "detached", timeout: 15_000 })
step(
  "Activity lists the film playing directly, and drops it when the player closes"
)

await admin.goto(`${BASE}/admin?tab=status`)
await admin.getByTestId("status-version").waitFor()
await admin.getByTestId("data-database").waitFor()
await admin.screenshot({ path: `${OUT}/71-system-status.png`, fullPage: true })
step("Status shows the version, disks and the data folder")

await admin.goto(`${BASE}/admin?tab=tasks`)
const filmsScan = admin
  .locator("[data-testid^='task-scan:']")
  .filter({ hasText: "Scan Films" })
await filmsScan.waitFor()
await filmsScan.getByRole("button", { name: "Run now" }).click()
await admin.waitForFunction(
  () =>
    [...document.querySelectorAll("[data-testid^='task-scan:']")].some(
      (row) =>
        row.textContent.includes("Scan Films") &&
        /seconds? ago|now/.test(row.textContent)
    ),
  null,
  { timeout: 60_000 }
)
await admin.screenshot({ path: `${OUT}/72-system-tasks.png` })
step("Tasks lists the libraries' scans and Run now scans one")

await admin.goto(`${BASE}/admin?tab=logs`)
await admin.getByLabel("Search the log").fill("Scanning Films")
await admin
  .getByTestId("log-entries")
  .locator("[data-level]")
  .filter({ hasText: "Scanning Films" })
  .first()
  .waitFor()
await admin.screenshot({ path: `${OUT}/73-system-logs.png` })
await admin.goto(`${BASE}/admin?tab=logs&level=errors`)
await admin.getByTestId("log-entries").waitFor({ state: "attached" })
await admin.waitForTimeout(500)
const levels = await admin
  .getByTestId("log-entries")
  .locator("[data-level]")
  .evaluateAll((rows) => rows.map((r) => r.dataset.level))
if (levels.some((l) => l !== "Error" && l !== "Fatal"))
  throw new Error(`the Errors filter showed ${[...new Set(levels)]}`)
const download = await admin.request.get(`${BASE}/api/system/logs/download`)
if (!download.ok())
  throw new Error(`the logs' zip answered ${download.status()}`)
await admin.close()
step("Logs finds the scan, filters errors, and downloads every day zipped")

// TV mode (M20): Edge on an Xbox (its user agent), driven by a controller the page reads through the Gamepad API (a
// fake one here: window.pad(button) presses a standard-mapping button). The hint until the first press; Home's posters
// and rows, ↑ never reaching the tabs, RB to a library's grid, its toolbar by a left stick click and back, RT/LT a
// screenful, ≡'s menu (not X's), B; Léon's page starts on Resume, A plays, ↑ brings the controls up
// on Play, ↑ again the seek bar, → scrubs with its thumbnail and seeks, B hides the controls, B leaves; Y searches;
// LB steps to the previous tab; and an Xbox app's controller keys (GamepadA, GamepadB) do the same.
{
  const xbox = await browser.newContext({
    viewport: { width: 1920, height: 1080 },
    colorScheme: "dark",
    userAgent:
      "Mozilla/5.0 (Windows NT 10.0; Win64; x64; Xbox; Xbox Series X) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0",
    storageState: await ctx.storageState(),
  })
  await xbox.addInitScript(() => {
    const buttons = Array.from({ length: 17 }, () => ({
      pressed: false,
      touched: false,
      value: 0,
    }))
    const pad = {
      id: "Xbox controller (walkthrough)",
      index: 0,
      connected: true,
      mapping: "standard",
      axes: [0, 0, 0, 0],
      buttons,
      timestamp: 0,
    }
    navigator.getGamepads = () => [pad]
    // Held as long as a thumb holds it: the page reads the controller once a frame, and a busy frame (a dialog's
    // first render) can take longer than a quicker press.
    window.pad = async (index, ms = 150) => {
      buttons[index].pressed = true
      await new Promise((r) => setTimeout(r, ms))
      buttons[index].pressed = false
      await new Promise((r) => setTimeout(r, 60))
    }
  })
  const tv = await xbox.newPage()
  tv.on("pageerror", (e) => {
    errors.push(`pageerror (TV): ${e.message}`)
    console.log(`pageerror (TV): ${e.message}`)
  })
  const [A, B, X, Y, LB, RB, LT, RT, MENU, LS] = [0, 1, 2, 3, 4, 5, 6, 7, 9, 10]
  const [UP, DOWN, RIGHT] = [12, 13, 15]
  const press = async (button) => {
    await tv.evaluate((b) => window.pad(b), button)
    await tv.waitForTimeout(80)
  }
  const focused = () =>
    tv.evaluate(() => {
      const el = document.activeElement
      return el && el !== document.body
        ? {
            tag: el.tagName.toLowerCase(),
            href: el.getAttribute("href"),
            role: el.getAttribute("role"),
            label: (el.getAttribute("aria-label") ?? el.textContent ?? "")
              .trim()
              .slice(0, 60),
            inNav: !!el.closest("header nav"),
            inToolbar: !!el.closest("[data-tv-toolbar]"),
            inMenu: !!el.closest('[data-tv-toolbar="menu"]'),
            inMain: !!el.closest("main"),
            current: el.getAttribute("aria-current"),
            play: el.hasAttribute("data-player-play"),
          }
        : null
    })
  // TV mode keeps its history in memory (Edge on the Xbox leaves game controls when the address changes): the page's
  // address is on <html data-tv-page>.
  const path = () =>
    tv.evaluate(
      () => document.documentElement.dataset.tvPage ?? location.pathname
    )
  const waitPath = async (test, what) => {
    for (let i = 0; i < 300; i++) {
      if (test(await path())) return
      await tv.waitForTimeout(100)
    }
    throw new Error(`TV: ${what}: on ${await path()}`)
  }
  const waitFocus = async (test, what) => {
    for (let i = 0; i < 30; i++) {
      const f = await focused()
      if (f && test(f)) return f
      await tv.waitForTimeout(100)
    }
    throw new Error(
      `TV: ${what}: focus is on ${JSON.stringify(await focused())}`
    )
  }

  await tv.goto(BASE + "/")
  if (
    !(await tv.evaluate(() =>
      document.documentElement.classList.contains("tv")
    ))
  )
    throw new Error("TV: an Xbox didn't get the TV layout")
  await tv.getByTestId("tv-hint").waitFor()
  await waitFocus((f) => f.inMain && f.href, "Home's start")
  // Down to a row of two posters or more (Continue watching may hold one), then along it.
  const rowSize = () =>
    tv.evaluate(
      () =>
        document.activeElement
          ?.closest("[data-tv-row]")
          ?.querySelectorAll("a[href]").length ?? 0
    )
  for (let i = 0; i < 6 && (await rowSize()) < 2; i++) await press(DOWN)
  const first = await waitFocus((f) => f.inMain && f.href, "a row of posters")
  await press(RIGHT)
  await tv.getByTestId("tv-hint").waitFor({ state: "detached" })
  await waitFocus((f) => f.href && f.href !== first.href, "→ along Home's row")
  await tv.screenshot({ path: `${OUT}/80-tv-home.png` })
  // The tabs are out of the D-pad's reach: ↑ stays on the page; RB steps along the tabs to Films.
  for (let i = 0; i < 6; i++) await press(UP)
  if ((await focused())?.inNav) throw new Error("TV: ↑ reached the tabs")
  // The person's menu is the toolbars' last stop: Home has no toolbar, so a left stick click goes straight to it; A
  // opens it, B closes it, B again is back on the poster.
  const homeItem = await focused()
  await press(LS)
  await waitFocus((f) => f.inMenu, "Home: a left stick click reaches the menu")
  await press(A)
  await tv.getByRole("menu").waitFor()
  await tv.screenshot({ path: `${OUT}/81b-tv-user-menu.png` })
  await press(B)
  await tv.getByRole("menu").waitFor({ state: "detached" })
  await waitFocus((f) => f.inMenu, "B closes the menu, focus on its button")
  await press(B)
  await waitFocus(
    (f) => f.href === homeItem.href,
    "B again, back on Home's poster"
  )
  const filmsLibrary = (
    await (await tv.request.get(BASE + "/api/libraries")).json()
  ).find((l) => l.name === "Films")
  for (
    let i = 0;
    i < 10 && !(await path()).includes(`/libraries/${filmsLibrary.id}`);
    i++
  ) {
    const was = await path()
    await press(RB)
    await waitPath((p) => p !== was, "RB to the next tab")
  }
  if (!(await path()).includes(`/libraries/${filmsLibrary.id}`))
    throw new Error(`TV: RB didn't reach Films: ${await path()}`)
  if (new URL(tv.url()).pathname !== "/")
    throw new Error(`TV: the address bar followed the page: ${tv.url()}`)
  const card = await waitFocus(
    (f) => f.inMain && f.href?.startsWith("/items/"),
    "the library's grid starts focused"
  )
  // The toolbar (Surprise me, Filter, sort, layout) is out of the D-pad's way: a left stick click goes there, → moves
  // along it, B is back on the poster; the click again too.
  await press(LS)
  await waitFocus((f) => f.inToolbar, "a left stick click reaches the toolbar")
  const firstTool = await focused()
  await press(RIGHT)
  await waitFocus(
    (f) => f.inToolbar && f.label !== firstTool.label,
    "→ along the toolbar"
  )
  await tv.screenshot({ path: `${OUT}/81a-tv-toolbar.png` })
  await press(UP)
  await waitFocus((f) => f.inMenu, "↑ from the toolbar reaches the menu")
  await press(B)
  await waitFocus((f) => f.href === card.href, "B back to the poster")
  await press(LS)
  await waitFocus((f) => f.inToolbar, "again")
  await press(LS)
  await waitFocus((f) => f.href === card.href, "and back with another click")
  // RT: a screenful down the grid (when it has a row below), LT back up.
  const rowBelow = await tv.evaluate(() => {
    const at = document.activeElement.getBoundingClientRect()
    return [...document.querySelectorAll("main a[href^='/items/']")].some(
      (a) => a.getBoundingClientRect().top > at.bottom
    )
  })
  await press(RT)
  if (rowBelow)
    await waitFocus(
      (f) => f.href?.startsWith("/items/") && f.href !== card.href,
      "RT jumps down the grid"
    )
  await press(LT)
  await waitFocus((f) => f.href === card.href, "LT jumps back up")
  // X and ≡ (a tap) open the poster's menu, B closes it.
  for (const [button, name] of [
    [X, "X"],
    [MENU, "≡"],
  ]) {
    await press(button)
    await tv.getByRole("menu").waitFor()
    if (button === MENU)
      await tv.screenshot({ path: `${OUT}/81-tv-library-menu.png` })
    await press(B)
    await tv.getByRole("menu").waitFor({ state: "detached" })
    await waitFocus((f) => f.href === card.href, `B closes ${name}'s menu`)
  }
  step(
    "TV layout: the hint until the controller's first press, Home's rows, the person's menu by a left stick click, RB to a library's grid (↑ never reaches the tabs), its toolbar by a left stick click and ↑ to the menu, X and ≡ open the menu, B closes it"
  )

  const films = await (await tv.request.get(BASE + "/api/libraries")).json()
  const films_ = films.find((l) => l.name === "Films")
  const leon = (
    await (
      await tv.request.get(BASE + `/api/items?libraryId=${films_.id}`)
    ).json()
  ).find((f) => f.title.startsWith("Léon") || f.title.startsWith("Second"))
  await tv.goto(`${BASE}/items/${leon.id}`)
  await waitFocus(
    (f) => /^(Play|Resume)/.test(f.label),
    "Léon's page starts on Play"
  )
  await tv.screenshot({ path: `${OUT}/82-tv-item.png` })
  await press(A)
  await waitPath((p) => p.startsWith("/play/"), "A plays")
  if (
    await tv
      .getByTestId("tap-to-play")
      .isVisible()
      .catch(() => false)
  )
    await tv.getByTestId("tap-to-play").click()
  await tv.waitForFunction(
    () => document.querySelector("video")?.currentTime > 0.5,
    null,
    { timeout: 30_000 }
  )
  await tv.getByTestId("seek-bar").waitFor({ state: "hidden" })
  await press(UP)
  await waitFocus((f) => f.play, "↑ brings the controls up on Play")
  await press(UP)
  await waitFocus((f) => f.role === "slider", "↑ again reaches the seek bar")
  const before = await tv.evaluate(
    () => document.querySelector("video").currentTime
  )
  await press(RIGHT)
  await press(RIGHT)
  await press(RIGHT)
  await tv.getByTestId("seek-preview").waitFor({ timeout: 5000 })
  await tv.screenshot({ path: `${OUT}/83-tv-scrub.png` })
  await tv.waitForFunction(
    (t) => document.querySelector("video").currentTime > t + 20,
    before,
    { timeout: 15_000 }
  )
  await press(B)
  await tv.getByTestId("seek-bar").waitFor({ state: "hidden" })
  if (!(await path()).startsWith("/play/"))
    throw new Error("TV: B with the controls up left the player")
  await press(B)
  await waitPath((p) => p.startsWith("/items/"), "B leaves the player")
  await waitFocus(
    (f) => /^(Play|Resume)/.test(f.label),
    "back on Léon's page, on Resume"
  )
  step(
    "TV layout: A plays, ↑ shows the controls on Play, the seek bar scrubs with its thumbnail and seeks, B hides them, B leaves"
  )

  // Back lands where the page was left; a new visit starts on Play. Léon → its actor (A on the name) → Léon's card on
  // the actor's page (A): Léon's page again, on Play, not on the actor's name (remembered by URL, it was: the user's
  // Xbox, 2026-12-04). B: the actor's page, on Léon's card; B again: Léon's page, on the actor's name.
  const pressOn = async (selector, what) => {
    await tv.locator(selector).first().waitFor()
    await tv.locator(selector).first().focus()
    await waitFocus((f) => f.inMain && f.href, what)
    await press(A)
  }
  await pressOn("main a[href^='/people/']", "Léon's actor")
  await waitPath((p) => p.startsWith("/people/"), "A opens the actor")
  const actor = await path()
  await pressOn(`main a[href='/items/${leon.id}']`, "Léon on the actor's page")
  await waitPath((p) => p === `/items/${leon.id}`, "A opens Léon")
  await waitFocus(
    (f) => /^(Play|Resume)/.test(f.label),
    "a new visit to Léon's page starts on Play"
  )
  await press(B)
  await waitPath((p) => p === actor, "B back to the actor")
  await waitFocus(
    (f) => f.href === `/items/${leon.id}`,
    "Back lands on Léon's card"
  )
  await press(B)
  await waitPath((p) => p === `/items/${leon.id}`, "B back to Léon")
  await waitFocus((f) => f.href === actor, "Back lands on the actor's name")
  step(
    "TV layout: Back lands where a page was left, a new visit to it starts on Play"
  )

  await press(Y)
  await tv.getByRole("dialog").getByRole("combobox").waitFor()
  await press(B)
  await tv.getByRole("dialog").waitFor({ state: "detached" })
  await press(LB)
  await waitPath((p) => p !== `/items/${leon.id}`, "LB to a tab")
  // An Xbox app's WebView2 sends the controller as keys: GamepadA (195) and GamepadB (196).
  await tv.goto(`${BASE}/items/${leon.id}`)
  await waitFocus((f) => /^(Play|Resume)/.test(f.label), "Léon's page again")
  const gamepadKey = (key, keyCode) =>
    tv.evaluate(
      ([key, keyCode]) =>
        (document.activeElement ?? document.body).dispatchEvent(
          new KeyboardEvent("keydown", { key, keyCode, bubbles: true })
        ),
      [key, keyCode]
    )
  await gamepadKey("GamepadA", 195)
  await waitPath((p) => p.startsWith("/play/"), "A plays")
  await tv.getByTestId("player").waitFor()
  // B hides the controls while it plays, and leaves once they're down (or paused).
  await gamepadKey("GamepadB", 196)
  await tv.waitForTimeout(300)
  if ((await path()).startsWith("/play/")) await gamepadKey("GamepadB", 196)
  await waitPath((p) => p.startsWith("/items/"), "B leaves the player")
  step(
    "TV layout: Y searches, LB steps to the previous tab, and an Xbox app's GamepadA and GamepadB keys play and leave"
  )

  // A show's page: ↓ goes into the open season at its top, never onto the season's tab panel itself (Base UI makes the
  // panel focusable: ↓ stopped on the whole episode list, then on the middle episode, the user's Xbox, 2026-12-04).
  const seriesLibrary = films.find((l) => l.name === "Series")
  const exampleShow = (
    await (
      await tv.request.get(BASE + `/api/items?libraryId=${seriesLibrary.id}`)
    ).json()
  ).find((s) => s.title === "Example Show")
  await tv.goto(`${BASE}/items/${exampleShow.id}`)
  await waitFocus((f) => f.inMain, "Example Show's page starts in it")
  const inSeason = () =>
    tv.evaluate(() => {
      const el = document.activeElement
      const panel = el?.closest('[role="tabpanel"]')
      if (!el || !panel) return null
      const episode = panel.querySelector("a[href^='/items/']")
      return {
        panel: el === panel,
        // At or above its first episode ("Mark all played" sits above them).
        top:
          !!episode &&
          (el === episode ||
            !!(
              el.compareDocumentPosition(episode) &
              Node.DOCUMENT_POSITION_FOLLOWING
            )),
        label: (el.textContent ?? "").trim().slice(0, 40),
      }
    })
  for (let i = 0; ; i++) {
    const s = await inSeason()
    if (s?.panel) throw new Error("TV: ↓ stopped on a season's whole tab panel")
    if (s) {
      if (!s.top)
        throw new Error(
          `TV: ↓ entered the season at ${s.label}, below its first episode`
        )
      break
    }
    if (i === 10)
      throw new Error(
        `TV: ↓ never reached the season: focus is on ${JSON.stringify(await focused())}`
      )
    await press(DOWN)
  }
  step(
    "TV layout: ↓ on a show's page goes into the season at its first episode, not onto the season's panel"
  )

  // A DVD's menu: the D-pad moves the disc's highlight and A presses it (its Back button, focused first, took A once:
  // the user's Xbox, 2026-11-25); B leaves.
  const paper = (
    await (
      await tv.request.get(BASE + `/api/items?libraryId=${films_.id}`)
    ).json()
  ).find((f) => f.title === "Paper Planes")
  await tv.goto(`${BASE}/disc/${paper.id}`)
  await tv.getByTestId("player").waitFor()
  await tv.mouse.move(900, 500)
  await tv.getByTestId("disc-menu-button").click()
  const discMenu = tv.getByTestId("disc-menu")
  const discCell = () => discMenu.getAttribute("data-cell")
  await tv.waitForFunction(
    () =>
      document
        .querySelector('[data-testid="disc-menu"]')
        ?.getAttribute("data-cell")
        ?.startsWith("vtsm1-"),
    null,
    { timeout: 60_000 }
  )
  const discRoot = await discCell()
  await tv.waitForTimeout(500)
  if (await tv.getByTestId("tap-to-play").isVisible())
    await tv.getByTestId("tap-to-play").click()
  const onDisc = await focused()
  if (onDisc?.label === "Back" || onDisc?.label === "Main menu")
    throw new Error(`TV: the disc menu starts on its ${onDisc.label} button`)
  const highlighted = async () =>
    Number(await discMenu.getAttribute("data-selected"))
  for (let i = 0; i < 6 && (await highlighted()) !== 3; i++) await press(RIGHT)
  if ((await highlighted()) !== 3)
    throw new Error(
      `TV: → didn't move the disc's highlight to Chapters (at ${await highlighted()})`
    )
  await press(A)
  for (let i = 0; i < 100 && (await discCell()) === discRoot; i++)
    await tv.waitForTimeout(100)
  if (!(await path()).startsWith("/disc/"))
    throw new Error(`TV: A on the disc menu left it, for ${await path()}`)
  if ((await discCell()) === discRoot)
    throw new Error("TV: A didn't press the disc's Chapters button")
  await press(B)
  await waitPath((p) => !p.startsWith("/disc/"), "B leaves the disc")
  step("TV layout: a DVD's menu by D-pad and A, B leaves it")

  // About → Open-source licenses by D-pad: ↓ to the link, A; a row opens with A, ↓ goes into its text and scrolls it
  // (`data-tv-scroll`), ↑ scrolls back, and only past its top goes on to the row again.
  await tv.goto(BASE + "/about")
  await tv.getByTestId("tmdb-notice").waitFor()
  for (
    let i = 0;
    i < 6 && (await focused())?.label !== "Open-source licenses";
    i++
  )
    await press(DOWN)
  await waitFocus(
    (f) => f.label === "Open-source licenses",
    "↓ reaches About's Open-source licenses"
  )
  await press(A)
  await waitPath((p) => p === "/about/licenses", "A opens the licenses")
  const serilogRow = tv
    .getByTestId("licenses-server")
    .getByRole("button", { name: /^Serilog \d/ })
  await serilogRow.focus()
  await press(A)
  await tv
    .getByTestId("licenses-server")
    .getByText("Apache License")
    .first()
    .waitFor()
  await press(DOWN)
  await waitFocus((f) => f.tag === "pre", "↓ goes into the license's text")
  const textTop = () => tv.evaluate(() => document.activeElement.scrollTop)
  await press(DOWN)
  await waitFocus(
    (f) => f.tag === "pre",
    "↓ scrolls the text, focus stays in it"
  )
  if (!((await textTop()) > 0))
    throw new Error("TV: ↓ didn't scroll the license's text")
  await tv.screenshot({ path: `${OUT}/81c-tv-licenses.png` })
  await press(UP)
  if ((await textTop()) !== 0)
    throw new Error("TV: ↑ didn't scroll the license's text back to its top")
  await press(UP)
  await waitFocus(
    (f) => f.label.startsWith("Serilog"),
    "↑ past the text's top, back on its row"
  )
  await xbox.close()
  step(
    "TV layout: About → Open-source licenses by D-pad and A, ↓ scrolls a license's text before moving on"
  )
}

// Sign in with a code: the Xbox app, signed out, lands on the sign-in page, which in the TV layout starts on a code and
// its QR; A on "Use a password" opens the form, B is back on the same code. A phone, signed out, opens the QR's
// address, signs in, comes back to it with the code, sees the Xbox app on this network and approves: the TV is in.
// A second TV's code denied on the phone says so on the TV, and a wrong code typed on the phone says it isn't valid.
{
  const appUserAgent =
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/150.0.0.0 Safari/537.36 Edg/150.0.0.0 Xbox StroopwafelCastXbox/0.9.2"
  const tvContext = () =>
    browser.newContext({
      viewport: { width: 1920, height: 1080 },
      colorScheme: "dark",
      userAgent: appUserAgent,
    })
  const signedOutTv = async () => {
    const context = await tvContext()
    const tv = await context.newPage()
    tv.on("pageerror", (e) => {
      errors.push(`pageerror (TV sign-in): ${e.message}`)
      console.log(`pageerror (TV sign-in): ${e.message}`)
    })
    await tv.goto(BASE + "/")
    const code = tv.getByTestId("sign-in-code")
    await code.waitFor()
    return { context, tv, code }
  }
  const codeOf = async (el) => (await el.textContent()).replace("-", "").trim()
  const tvPage = (tv) =>
    tv.evaluate(
      () => document.documentElement.dataset.tvPage ?? location.pathname
    )
  const appKey = (tv, key, keyCode) =>
    tv.evaluate(
      ([key, keyCode]) =>
        (document.activeElement ?? document.body).dispatchEvent(
          new KeyboardEvent("keydown", { key, keyCode, bubbles: true })
        ),
      [key, keyCode]
    )

  const first = await signedOutTv()
  if (!(await tvPage(first.tv)).startsWith("/login"))
    throw new Error(`TV sign-in: on ${await tvPage(first.tv)}, not /login`)
  await first.tv.getByTestId("sign-in-qr").waitFor()
  const code = await codeOf(first.code)
  await first.tv.screenshot({ path: `${OUT}/84-tv-sign-in-code.png` })
  await first.tv.waitForFunction(() =>
    document.activeElement?.textContent?.includes("Use a password")
  )
  await appKey(first.tv, "GamepadA", 195)
  await first.tv.locator("#username").waitFor()
  await first.tv.waitForFunction(
    () => document.activeElement?.id === "username"
  )
  // The form by controller (the user's Xbox, 2026-12-04: the D-pad opened the console's keyboard on every field, which
  // then had the D-pad; A on a field opened nothing; A on "Keep me signed in" sent the form): the D-pad moves onto a
  // field quietly (`inputmode="none"`), A opens its keyboard (its own mode back), Enter on it goes on to the next
  // field, and A ticks the checkbox without sending the form.
  const onForm = () =>
    first.tv.evaluate(() => {
      const el = document.activeElement
      return {
        id: el?.id,
        role: el?.getAttribute("role"),
        mode: el?.getAttribute("inputmode"),
        checked: el?.getAttribute("aria-checked"),
        invalid: window.__invalid ?? 0,
      }
    })
  const formIs = async (want, what) => {
    for (let i = 0; i < 30; i++) {
      const at = await onForm()
      if (Object.entries(want).every(([k, v]) => at[k] === v)) return
      await first.tv.waitForTimeout(50)
    }
    throw new Error(`TV sign-in: ${what}: ${JSON.stringify(await onForm())}`)
  }
  await first.tv.evaluate(() =>
    document
      .querySelector("form")
      .addEventListener(
        "invalid",
        () => (window.__invalid = (window.__invalid ?? 0) + 1),
        true
      )
  )
  await appKey(first.tv, "GamepadDPadDown", 204)
  await formIs({ id: "password", mode: "none" }, "↓ onto the password, quietly")
  await appKey(first.tv, "GamepadDPadUp", 203)
  await formIs({ id: "username", mode: "none" }, "↑ back onto the username")
  await appKey(first.tv, "GamepadA", 195)
  await formIs(
    { id: "username", mode: null },
    "A opens the username's keyboard"
  )
  await first.tv.keyboard.type("x")
  await first.tv.keyboard.press("Enter")
  await formIs({ id: "password", mode: null }, "Enter goes on to the password")
  await appKey(first.tv, "GamepadDPadDown", 204)
  await formIs(
    { role: "checkbox", checked: "true" },
    "↓ onto Keep me signed in"
  )
  await appKey(first.tv, "GamepadA", 195)
  await formIs(
    { role: "checkbox", checked: "false", invalid: 0 },
    "A unticks Keep me signed in without sending the form"
  )
  await appKey(first.tv, "GamepadA", 195)
  await formIs({ role: "checkbox", checked: "true", invalid: 0 }, "A ticks it")
  await appKey(first.tv, "GamepadB", 196)
  await first.code.waitFor()
  if ((await codeOf(first.code)) !== code)
    throw new Error("TV sign-in: back from the password form, a new code")

  const phoneContext = await browser.newContext({
    viewport: { width: 390, height: 844 },
    colorScheme: "dark",
    userAgent:
      "Mozilla/5.0 (iPhone; CPU iPhone OS 26_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.1 Mobile/15E148 Safari/604.1",
  })
  const phone = await phoneContext.newPage()
  phone.on("pageerror", (e) => {
    errors.push(`pageerror (phone): ${e.message}`)
    console.log(`pageerror (phone): ${e.message}`)
  })
  await phone.goto(`${BASE}/link?code=${code}`)
  await phone.waitForURL("**/login?**")
  await phone.fill("#username", "admin")
  await phone.fill("#password", "correct horse")
  await phone.click("button[type=submit]")
  await phone.waitForURL(`**/link?code=${code}`)
  const device = await phone.getByTestId("link-device").textContent()
  const network = await phone.getByTestId("link-network").textContent()
  if (device !== "StroopwafelCast app on Xbox" || network !== "This network")
    throw new Error(`TV sign-in: the phone sees ${device} on ${network}`)
  await phone.screenshot({ path: `${OUT}/85-link.png` })
  await phone.getByRole("button", { name: /^Sign in as / }).click()
  await phone.getByTestId("link-done").waitFor()
  for (let i = 0; i < 100 && (await tvPage(first.tv)).startsWith("/login"); i++)
    await first.tv.waitForTimeout(100)
  if ((await tvPage(first.tv)).startsWith("/login"))
    throw new Error("TV sign-in: still on the sign-in page after approval")
  await first.context.close()
  step(
    "sign in with a code: the Xbox app shows a code and its QR (A to the password form, B back), a signed-out phone opens the QR's address through the sign-in page, approves, and the TV is in"
  )

  const second = await signedOutTv()
  await phone.goto(`${BASE}/link?code=${await codeOf(second.code)}`)
  await phone.getByRole("button", { name: "Deny" }).click()
  await phone.getByText("Denied.").waitFor()
  await second.tv.getByText("The code was denied.").waitFor({ timeout: 10_000 })
  await second.context.close()
  await phone.goto(`${BASE}/link`)
  // The dash comes by itself, and the last character goes on without Next.
  await phone.locator("#code").pressSequentially("aaaa")
  if ((await phone.locator("#code").inputValue()) !== "AAA-A")
    throw new Error("sign in with a code: no dash while typing")
  await phone.locator("#code").pressSequentially("aa")
  await phone.getByText("That code isn't valid or has expired.").waitFor()
  // It stays there to correct: Backspace takes the error away and the last character out.
  await phone.keyboard.press("Backspace")
  await phone
    .getByText("That code isn't valid or has expired.")
    .waitFor({ state: "detached" })
  if ((await phone.locator("#code").inputValue()) !== "AAA-AA")
    throw new Error("sign in with a code: a wrong code can't be corrected")
  await phoneContext.close()
  step(
    "sign in with a code: a denied code says so on the TV, a wrong one on the phone"
  )
}

console.log(
  errors.length ? `ERRORS:\n${errors.join("\n")}` : "no console errors"
)
await browser.close()
if (errors.length) process.exit(1)
