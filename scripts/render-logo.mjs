// Draws the logo (a stroopwafel with a play button, broadcasting) and writes every PNG made from it, and the Windows icon.
// Run from the repo root: node scripts/render-logo.mjs  (headless Chromium from web/node_modules; font: Ubuntu).
// It also writes the website's (stroopwafelcast.org) and the Xbox app's (stroopwafelcast-xbox) when their repos are cloned
// next to this one, or at --site <dir> and --xbox <dir>.
import { existsSync, writeFileSync } from "node:fs"
import { createRequire } from "node:module"

const { chromium } = createRequire(new URL("../web/package.json", import.meta.url))("playwright")

const lattice = Array.from({ length: 17 }, (_, i) => i * 12 - 156)
  .map((o) => `<path d="M${o} -60 l120 120 M${o} 60 l120 -120"/>`)
  .join("")

// 100 x 100, centred on 0,0.
const mark = `
  <defs><clipPath id="c"><circle r="40"/></clipPath></defs>
  <g transform="translate(-6 6)">
    <circle r="40" fill="#d98c2b"/>
    <g clip-path="url(#c)" stroke="#a85d12" stroke-width="3.2" fill="none">${lattice}</g>
    <circle r="38" fill="none" stroke="#f0b45a" stroke-width="4"/>
    <circle r="19" fill="#4a2508"/>
    <path d="M-6 -10 L12 0 L-6 10 Z" fill="#ffe3b0" stroke="#ffe3b0" stroke-width="3" stroke-linejoin="round"/>
  </g>
  <g transform="translate(-6 6)" fill="none" stroke="#d98c2b" stroke-width="4.5" stroke-linecap="round">
    <path d="M16 -43.9 A46.7 46.7 0 0 1 43.9 -16"/>
    <path d="M19 -52.3 A55.6 55.6 0 0 1 52.3 -19"/>
  </g>`

const markSvg = (size, { background, scale = 1, radius = 0 } = {}) =>
  `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="-50 -50 100 100">` +
  (background ? `<rect x="-50" y="-50" width="100" height="100" rx="${radius}" fill="${background}"/>` : "") +
  `<g transform="scale(${scale})">${mark}</g></svg>`

const wordmark = `<div id="w" style="display:inline-block;white-space:nowrap;font:700 80px/98px Ubuntu,sans-serif;
  letter-spacing:-1.5px;padding:0 4px;color:#dc9230">Stroopwafel<span style="color:#bd6c17">Cast</span></div>`

const browser = await chromium.launch()
const page = await browser.newPage({ viewport: { width: 1280, height: 720 } })
async function png(file, html, selector) {
  await page.setContent(`<style>html,body{margin:0;background:transparent}svg{display:block}</style>${html}`)
  await page.evaluate(() => document.fonts.ready)
  await page.locator(selector).screenshot({ path: file, omitBackground: true })
}
const dark = "#1c120a"
writeFileSync("web/src/assets/stroopwafelcast-mark.svg", markSvg(128) + "\n")
await png("web/src/assets/stroopwafelcast.png", wordmark, "#w")
await png("web/src/assets/mark.png", markSvg(128, { scale: 0.96 }), "svg")
await png("web/public/favicon.png", markSvg(64, { background: dark, radius: 18, scale: 0.86 }), "svg")
await png("web/public/apple-touch-icon.png", markSvg(180, { background: dark, scale: 0.82 }), "svg")
await png("web/public/icon-192.png", markSvg(192, { background: dark, scale: 0.82 }), "svg")
await png("web/public/icon-512.png", markSvg(512, { background: dark, scale: 0.82 }), "svg")
await png("web/public/icon-512-maskable.png", markSvg(512, { background: dark, scale: 0.66 }), "svg")

// The Xbox app (its own repo, cloned next to this one; docs/xbox-app.md): tiles and splash at 100 % and 200 %, and the
// address page's logo. Skipped when it isn't cloned there.
// The mark beside the wordmark, `height` high.
const lockup = (height) =>
  `<div style="display:flex;align-items:center;gap:${height * 0.12}px">${markSvg(height)}` +
  `<div style="white-space:nowrap;font:700 ${height * 0.46}px/1 Ubuntu,sans-serif;letter-spacing:${-height * 0.009}px;` +
  `color:#dc9230">Stroopwafel<span style="color:#bd6c17">Cast</span></div></div>`
const box = (width, height, inner, background = "transparent") =>
  `<div id="b" style="width:${width}px;height:${height}px;display:flex;align-items:center;justify-content:center;` +
  `background:${background}">${inner}</div>`
const xboxArg = process.argv.indexOf("--xbox")
const xboxRepo = xboxArg > 0 ? process.argv[xboxArg + 1] : "../stroopwafelcast-xbox"
const xbox = `${xboxRepo}/StroopwafelCast.Xbox/Assets`
for (const [scale, s] of existsSync(xbox) ? [["scale-100", 1], ["scale-200", 2]] : []) {
  await png(`${xbox}/Square44x44Logo.${scale}.png`, markSvg(44 * s, { scale: 0.96 }), "svg")
  await png(`${xbox}/StoreLogo.${scale}.png`, markSvg(50 * s, { background: dark, scale: 0.82 }), "svg")
  await png(`${xbox}/Square150x150Logo.${scale}.png`, markSvg(150 * s, { background: dark, scale: 0.6 }), "svg")
  await png(`${xbox}/Wide310x150Logo.${scale}.png`, box(310 * s, 150 * s, lockup(44 * s), dark), "#b")
  await png(`${xbox}/SplashScreen.${scale}.png`, box(620 * s, 300 * s, lockup(96 * s)), "#b")
}
if (existsSync(xbox)) await png(`${xbox}/Lockup.png`, `<div id="b" style="display:inline-block;padding:0 4px">${lockup(192)}</div>`, "#b")

// The Xbox app's Store listing (Store/ in its repo, uploaded by hand in Partner Center; the sizes it asks for an app on Xbox).
// The mark on a dark glow with the waffle's lattice and its broadcast arcs spreading out. Titled images keep the title in
// the top two-thirds (the Store lays text over the bottom third); the super hero art and the promotional square have no
// text, as asked.
const tagline = "Films, series, music, live TV and radio, from your own server"
const title = (top, px) =>
  `<div style="position:absolute;left:0;right:0;top:${top}px;text-align:center;white-space:nowrap;` +
  `font:700 ${px}px/1.2 Ubuntu,sans-serif;letter-spacing:${-px * 0.019}px;color:#dc9230">` +
  `Stroopwafel<span style="color:#bd6c17">Cast</span></div>`
const line = (top, px, width, text) =>
  `<div style="position:absolute;left:50%;top:${top}px;width:${width}px;margin-left:${-width / 2}px;text-align:center;` +
  `font:500 ${px}px/1.3 Ubuntu,sans-serif;color:#f0d9b5">${text}</div>`
// The mark `size` wide, centred at x, y, with what goes on top of the scene.
function scene(width, height, { x, y, size }, over = "") {
  const k = size / 100
  const [cx, cy] = [x - 6 * k, y + 6 * k] // the disc's centre
  const arc = (r, opacity) => {
    const [from, to] = [(-74 * Math.PI) / 180, (-16 * Math.PI) / 180]
    const R = r * k
    return `<path stroke-opacity="${opacity}" d="M${cx + R * Math.cos(from)} ${cy + R * Math.sin(from)} ` +
      `A${R} ${R} 0 0 1 ${cx + R * Math.cos(to)} ${cy + R * Math.sin(to)}"/>`
  }
  const step = 12 * k
  const far = Math.hypot(width, height)
  return `<div id="b" style="position:relative;overflow:hidden;width:${width}px;height:${height}px;` +
    `background:radial-gradient(circle at ${cx}px ${cy}px,#45270e 0,#25170b ${size * 0.95}px,#130b05 ${far * 0.7}px)">` +
    `<svg width="${width}" height="${height}" style="position:absolute;inset:0;` +
    `mask-image:radial-gradient(circle at ${cx}px ${cy}px,#000 ${size * 0.45}px,transparent ${size * 1.7}px)">` +
    `<defs><pattern id="l" width="${step}" height="${step}" patternUnits="userSpaceOnUse" ` +
    `patternTransform="rotate(45 ${cx} ${cy}) translate(${cx} ${cy})">` +
    `<path d="M0 0V${step}M0 0H${step}" stroke="#d98c2b" stroke-opacity="0.08" stroke-width="${1.6 * k}"/></pattern></defs>` +
    `<rect width="100%" height="100%" fill="url(#l)"/></svg>` +
    `<svg width="${width}" height="${height}" style="position:absolute;inset:0">` +
    `<g fill="none" stroke="#d98c2b" stroke-width="${4.5 * k}" stroke-linecap="round">` +
    `${arc(66, 0.5)}${arc(78, 0.32)}${arc(91, 0.2)}${arc(105, 0.11)}</g></svg>` +
    `<div style="position:absolute;left:${x - size / 2}px;top:${y - size / 2}px">${markSvg(size)}</div>${over}</div>`
}
async function art(file, width, height, html) {
  await page.setViewportSize({ width, height })
  await png(file, html, "#b")
}
const store = `${xboxRepo}/Store`
if (existsSync(store)) {
  // Store logos: 2:3 poster art and 1:1 box art (both required on Xbox, with the title), the 1:1 app tile.
  await art(`${store}/PosterArt-1440x2160.png`, 1440, 2160,
    scene(1440, 2160, { x: 720, y: 600, size: 720 }, title(1010, 150) + line(1240, 58, 1100, tagline)))
  await art(`${store}/BoxArt-2160x2160.png`, 2160, 2160,
    scene(2160, 2160, { x: 1080, y: 690, size: 820 }, title(1150, 210)))
  await art(`${store}/AppTile-300x300.png`, 300, 300,
    `<div id="b">${markSvg(300, { background: dark, scale: 0.82 })}</div>`)
  // Display art: 16:9 super hero art (no text), and Xbox's titled hero art, branded key art and promotional square.
  await art(`${store}/SuperHeroArt-3840x2160.png`, 3840, 2160, scene(3840, 2160, { x: 2620, y: 840, size: 1240 }))
  await art(`${store}/TitledHeroArt-1920x1080.png`, 1920, 1080,
    scene(1920, 1080, { x: 960, y: 290, size: 400 }, title(530, 120)))
  await art(`${store}/BrandedKeyArt-584x800.png`, 584, 800,
    scene(584, 800, { x: 292, y: 225, size: 290 }, title(395, 58)))
  await art(`${store}/PromotionalSquareArt-1080x1080.png`, 1080, 1080, scene(1080, 1080, { x: 540, y: 540, size: 600 }))
  await page.setViewportSize({ width: 1280, height: 720 })
}

// The Windows icon (docs/windows.md): the exe's, the installer's and the Start menu's. 256 px as PNG, the smaller
// sizes as plain bitmaps (32-bit BGRA, bottom-up, with an empty AND mask), which every part of Windows reads.
async function pixels(size) {
  await page.setContent(`<canvas id="c" width="${size}" height="${size}"></canvas>`)
  return page.evaluate(async ([svg, size]) => {
    const image = new Image()
    image.src = "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svg)
    await image.decode()
    const context = document.getElementById("c").getContext("2d")
    context.drawImage(image, 0, 0, size, size)
    return Array.from(context.getImageData(0, 0, size, size).data)
  }, [markSvg(size, { scale: 0.96 }), size])
}
function bitmap(size, rgba) {
  const header = Buffer.alloc(40)
  header.writeUInt32LE(40, 0)
  header.writeInt32LE(size, 4)
  header.writeInt32LE(size * 2, 8) // the colours and the mask
  header.writeUInt16LE(1, 12)
  header.writeUInt16LE(32, 14)
  const colours = Buffer.alloc(size * size * 4)
  for (let y = 0; y < size; y++)
    for (let x = 0; x < size; x++) {
      const from = (y * size + x) * 4
      const to = ((size - 1 - y) * size + x) * 4
      colours.set([rgba[from + 2], rgba[from + 1], rgba[from], rgba[from + 3]], to)
    }
  const mask = Buffer.alloc(Math.ceil(size / 32) * 4 * size)
  return Buffer.concat([header, colours, mask])
}
const images = []
for (const size of [16, 20, 24, 32, 40, 48, 64]) images.push([size, bitmap(size, await pixels(size))])
await page.setContent(markSvg(256, { scale: 0.96 }))
images.push([256, await page.locator("svg").screenshot({ omitBackground: true })])
const directory = Buffer.alloc(6 + 16 * images.length)
directory.writeUInt16LE(1, 2)
directory.writeUInt16LE(images.length, 4)
let offset = directory.length
images.forEach(([size, data], i) => {
  const entry = 6 + 16 * i
  directory.writeUInt8(size % 256, entry) // 0 means 256
  directory.writeUInt8(size % 256, entry + 1)
  directory.writeUInt16LE(1, entry + 4)
  directory.writeUInt16LE(32, entry + 6)
  directory.writeUInt32LE(data.length, entry + 8)
  directory.writeUInt32LE(offset, entry + 12)
  offset += data.length
})
writeFileSync("windows/stroopwafelcast.ico", Buffer.concat([directory, ...images.map(([, data]) => data)]))

// The website (its own repo, StroopwafelCast/stroopwafelcast.org): favicon, the lockup for its header and hero, and the
// picture link previews show (Open Graph, 1200 × 630).
const siteArg = process.argv.indexOf("--site")
const site = siteArg > 0 ? process.argv[siteArg + 1] : "../stroopwafelcast.org"
if (existsSync(site)) {
  writeFileSync(`${site}/public/favicon.svg`, markSvg(64, { background: dark, radius: 18, scale: 0.86 }) + "\n")
  await png(`${site}/public/apple-touch-icon.png`, markSvg(180, { background: dark, scale: 0.82 }), "svg")
  await png(`${site}/src/assets/lockup.png`, `<div id="b" style="display:inline-block;padding:0 4px">${lockup(128)}</div>`, "#b")
  await png(`${site}/public/og.png`, box(1200, 630,
    `<div style="display:flex;flex-direction:column;align-items:center;gap:36px">${lockup(150)}` +
    `<div style="font:500 34px/1.3 Ubuntu,sans-serif;color:#f0d9b5">Films, series, music, live TV and radio, from your own server</div></div>`,
    dark), "#b")
}
await browser.close()
