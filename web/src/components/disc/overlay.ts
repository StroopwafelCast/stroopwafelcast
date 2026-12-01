import type { Schemas } from "@/api/client"

export type MenuCell = Schemas["DvdMenuCell"]
export type Highlight = Schemas["DvdMenuHighlight"]
export type Button = Schemas["DvdMenuButton"]
export type Overlay = Schemas["DvdMenuOverlay"]

/** Display types of button groups: 0 normal (4:3), 1 wide (16:9), 2 letterbox, 4 pan-scan. */
const WIDE = 1
const NORMAL = 0

/** The overlay's pixel values (0–3), from the (value, run − 1) pairs the server sends. */
export function decodePixels(base64: string, length: number): Uint8Array {
  const raw = atob(base64)
  const out = new Uint8Array(length)
  let at = 0
  for (let i = 0; i + 1 < raw.length && at < length; i += 2) {
    const value = raw.charCodeAt(i)
    const run = raw.charCodeAt(i + 1) + 1
    out.fill(value, at, Math.min(length, at + run))
    at += run
  }
  return out
}

/** The buttons laid out for a 16:9 screen showing a 16:9 picture (else the normal or the first layout). */
export function buttonsFor(
  highlight: Highlight | null,
  widescreen: boolean
): Button[] {
  if (!highlight) return []
  const groups = highlight.groups
  const group =
    (widescreen ? groups.find((g) => g.displayType === WIDE) : undefined) ??
    groups.find((g) => g.displayType === NORMAL) ??
    groups[0]
  return group?.buttons ?? []
}

/** The highlight in effect at `time` seconds into the cell. */
export function highlightAt(cell: MenuCell, time: number): Highlight | null {
  let current: Highlight | null = null
  for (const h of cell.highlights) {
    if (h.start <= time + 0.05 && (h.end === null || time < h.end)) current = h
  }
  // Before any starts (a fraction of a second into the cell), the first one: a still shows its buttons at once.
  return current ?? (cell.still ? (cell.highlights[0] ?? null) : null)
}

/**
 * When picking ends in this cell (BTN_SL_E_PTM), or null when it doesn't. A player's clock stands still while a menu
 * holds its still, so a select end past the cell's own picture never comes.
 */
function selectEnd(highlight: Highlight, duration: number) {
  return highlight.selectEnd !== null && highlight.selectEnd <= duration + 0.05
    ? highlight.selectEnd
    : null
}

/** Whether the highlight's buttons can still be picked at `time` (seconds into a cell of `duration`). */
export function selectable(
  highlight: Highlight | null,
  time: number,
  duration: number
) {
  if (!highlight) return false
  const end = selectEnd(highlight, duration)
  return end === null || time < end
}

/**
 * The button the disc presses by itself at `time`, or 0: its forced button (FOAC_BTNN) once picking has ended, a
 * menu's timeout (DVD authoring tools' "after 60 s, play the film").
 */
export function forcedPress(
  highlight: Highlight | null,
  time: number,
  duration: number
) {
  if (!highlight || highlight.forcedActivate <= 0) return 0
  const end = selectEnd(highlight, duration)
  return end !== null && time >= end ? highlight.forcedActivate : 0
}

/**
 * The overlay of subpicture `stream` at `time`. Menus put the 16:9 layout in its own stream; the PGC says which stream
 * that is (`physical`), else the first overlay there is.
 */
export function overlayAt(
  cell: MenuCell,
  time: number,
  physical: number | null
): Overlay | null {
  const candidates = cell.overlays.filter(
    (o) => physical === null || o.stream === physical
  )
  const list = candidates.length ? candidates : cell.overlays
  let current: Overlay | null = null
  for (const o of list) {
    if (o.start <= time + 0.05 && (o.end === null || time < o.end)) current = o
  }
  return current ?? (cell.still ? (list[0] ?? null) : null)
}

/** "#rrggbb" → [r, g, b]. */
function rgb(hex: string | undefined): [number, number, number] {
  if (!hex || hex.length !== 7) return [0, 0, 0]
  const n = parseInt(hex.slice(1), 16)
  return [(n >> 16) & 0xff, (n >> 8) & 0xff, n & 0xff]
}

export type ButtonState = { number: number; activated: boolean } | null

/**
 * Paints an overlay into RGBA (`width` × `height`, the storage size): every pixel takes its palette colour and alpha
 * from the overlay's own colours, except inside the highlighted button, where its colour table's select (or, while
 * pressed, action) colours apply. Index nibbles go 3, 2, 1, 0 from the top of each 16 bits.
 */
export function paint(
  out: Uint8ClampedArray,
  width: number,
  height: number,
  overlay: Overlay,
  pixels: Uint8Array,
  palette: readonly string[],
  highlight: Highlight | null,
  buttons: readonly Button[],
  state: ButtonState
) {
  out.fill(0)
  const colours = palette.map(rgb)
  const own = [0, 1, 2, 3].map((v) => ({
    rgb: colours[overlay.colours[v] ?? 0] ?? [0, 0, 0],
    alpha: Math.round(((overlay.contrasts[v] ?? 0) * 255) / 15),
  }))
  const button = state
    ? buttons.find((b) => b.number === state.number)
    : undefined
  const table =
    button && highlight && button.colourTable > 0
      ? highlight.colours[button.colourTable - 1]
      : undefined
  const word = table ? (state!.activated ? table.action : table.select) : 0
  const lit = [0, 1, 2, 3].map((v) => ({
    rgb: colours[Math.floor(word / 2 ** (16 + 4 * v)) & 0xf] ?? [0, 0, 0],
    alpha: Math.round((((word >> (4 * v)) & 0xf) * 255) / 15),
  }))
  for (let y = 0; y < overlay.height; y++) {
    const sy = overlay.y + y
    if (sy < 0 || sy >= height) continue
    for (let x = 0; x < overlay.width; x++) {
      const sx = overlay.x + x
      if (sx < 0 || sx >= width) continue
      const value = pixels[y * overlay.width + x]
      const inside =
        table &&
        button &&
        sx >= button.x1 &&
        sx <= button.x2 &&
        sy >= button.y1 &&
        sy <= button.y2
      const c = inside ? lit[value] : own[value]
      if (!c.alpha) continue
      const at = (sy * width + sx) * 4
      out[at] = c.rgb[0]
      out[at + 1] = c.rgb[1]
      out[at + 2] = c.rgb[2]
      out[at + 3] = c.alpha
    }
  }
}
