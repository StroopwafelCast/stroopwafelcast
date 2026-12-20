// A friend's first evening with the Docker image: open it, create the account, add /media/films, let it scan (with the
// built-in TMDB key: real posters and titles), and play both films (one direct, one converted).
//   BASE=http://localhost:8097 OUT=/tmp/shots node e2e/friend.mjs
import { chromium } from "playwright"

const BASE = process.env.BASE ?? "http://localhost:8097"
const OUT = process.env.OUT ?? "/tmp"
const browser = await chromium.launch({
  headless: true,
  args: ["--disable-features=HardwareMediaKeyHandling"],
})
const page = await browser.newPage({
  viewport: { width: 1440, height: 900 },
  colorScheme: "dark",
})
const errors = []
// 401: the "who am I" check before the account exists.
page.on(
  "console",
  (m) =>
    m.type() === "error" &&
    !/status of 401/.test(m.text()) &&
    errors.push(m.text())
)
page.on("pageerror", (e) => errors.push(e.message))
page.on(
  "response",
  (r) =>
    r.status() >= 400 &&
    r.status() !== 401 &&
    console.log(`${r.status()} ${r.request().method()} ${r.url()}`)
)
const t0 = Date.now()
const step = (msg) =>
  console.log(`[${((Date.now() - t0) / 1000).toFixed(1)}s] ${msg}`)
const shot = (name) => page.screenshot({ path: `${OUT}/${name}.png` })

await page.goto(BASE + "/")
await page.waitForURL("**/setup")
await shot("f1-setup")
await page.getByRole("button", { name: "Next" }).click()
await page.fill("#username", "friend")
await page.fill("#password", "correct horse")
await page.fill("#confirm", "correct horse")
await page.click("button[type=submit]")
await page.getByRole("heading", { name: "Your media" }).waitFor()
await page.getByRole("checkbox", { name: "Movies" }).click()
await page.getByRole("button", { name: "Next" }).click()
// compose.yaml mounts the films there, so the wizard fills it in by itself.
const folder = page.locator("input[placeholder='/media/films']")
await page.getByText(/^\d+ items?$/).waitFor()
if ((await folder.inputValue()) !== "/media/films")
  throw new Error(`The wizard filled in "${await folder.inputValue()}"`)
await shot("f2-folder")
await page.getByRole("button", { name: "Next" }).click()
await page.getByRole("button", { name: "Finish" }).click()
await page.waitForURL(BASE + "/")
step("account and /media/films added")

// The scan matches both films on TMDB (the built-in key) and shows their posters.
const matched = async () => {
  const items = await page.evaluate(async () => {
    const libs = await (await fetch("/api/libraries")).json()
    return (await fetch(`/api/items?libraryId=${libs[0].id}`)).json()
  })
  return items.map((i) => i.title)
}
for (let i = 0; i < 90; i++) {
  const titles = await matched()
  if (titles.includes("Big Buck Bunny") && titles.includes("Sintel")) break
  if (i === 89) throw new Error(`not matched: ${JSON.stringify(titles)}`)
  await page.waitForTimeout(1000)
}
await page.reload()
await page
  .getByRole("region", { name: /^Recently added/ })
  .first()
  .waitFor()
await page.waitForFunction(
  () =>
    [...document.querySelectorAll("img")].filter(
      (img) => img.complete && img.naturalWidth > 0
    ).length >= 2
)
await shot("f3-home")
step("scanned: Big Buck Bunny and Sintel matched on TMDB, posters shown")

const tmdb = await page.evaluate(async () => (await fetch("/api/scans")).json())
if (!tmdb.tmdb.configured || tmdb.tmdb.lastError)
  throw new Error(`TMDB: ${JSON.stringify(tmdb.tmdb)}`)

// Play both: Big Buck Bunny (H.264/AAC MKV: remuxed) and Sintel (HEVC 10-bit + AC-3: converted).
async function play(title) {
  const items = await page.evaluate(async () => {
    const libs = await (await fetch("/api/libraries")).json()
    return (await fetch(`/api/items?libraryId=${libs[0].id}`)).json()
  })
  const item = items.find((i) => i.title === title)
  await page.goto(`${BASE}/play/${item.id}`)
  // A page load isn't a click: Chrome may refuse to start playing, and the player offers its Play button.
  await page.waitForFunction(
    () =>
      document.querySelector("video")?.currentTime > 0.3 ||
      document.querySelector("[data-testid=tap-to-play]"),
    undefined,
    { timeout: 60_000 }
  )
  if (await page.getByTestId("tap-to-play").isVisible())
    await page.getByTestId("tap-to-play").click()
  await page.waitForFunction(
    () => document.querySelector("video")?.currentTime > 2,
    undefined,
    { timeout: 60_000 }
  )
  const size = await page.evaluate(() => {
    const v = document.querySelector("video")
    return `${v.videoWidth}x${v.videoHeight}`
  })
  await shot(`f4-play-${title.replaceAll(" ", "-")}`)
  step(`${title} plays (${size})`)
}
await play("Big Buck Bunny")
await play("Sintel")

const about = await (async () => {
  await page.goto(BASE + "/about")
  await page.getByTestId("app-version").waitFor()
  return page.getByTestId("app-version").innerText()
})()
await shot("f5-about")
step(`About: ${about.trim()}`)

await browser.close()
if (errors.length) {
  console.log(errors.join("\n"))
  throw new Error(`${errors.length} console errors`)
}
console.log("no console errors")
