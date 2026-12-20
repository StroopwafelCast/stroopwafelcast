import type { Direction } from "./commands"
import { isTextField, quiet } from "./keyboard"

export interface Box {
  left: number
  top: number
  right: number
  bottom: number
}

interface Measure {
  /** Overlaps on the other axis (in the same row for left/right, the same column for up/down). */
  aligned: boolean
  score: number
  tie: number
}

function measure(from: Box, to: Box, direction: Direction): Measure | null {
  const horizontal = direction === "left" || direction === "right"
  const forward = direction === "right" || direction === "down"
  const [fromStart, fromEnd] = horizontal
    ? [from.left, from.right]
    : [from.top, from.bottom]
  const [toStart, toEnd] = horizontal
    ? [to.left, to.right]
    : [to.top, to.bottom]
  const fromCentre = (fromStart + fromEnd) / 2
  const toCentre = (toStart + toEnd) / 2
  // Further that way: its middle past ours and its near edge past our near edge (a button over a card's corner isn't).
  if (
    forward
      ? toCentre <= fromCentre + 1 || toStart <= fromStart + 1
      : toCentre >= fromCentre - 1 || toEnd >= fromEnd - 1
  )
    return null
  const gap = Math.max(0, forward ? toStart - fromEnd : fromStart - toEnd)
  const [a0, a1] = horizontal
    ? [from.top, from.bottom]
    : [from.left, from.right]
  const [b0, b1] = horizontal ? [to.top, to.bottom] : [to.left, to.right]
  const aligned = Math.min(a1, b1) - Math.max(a0, b0) > 0
  const across = aligned ? 0 : Math.max(b0 - a1, a0 - b1)
  return {
    aligned,
    score: gap + across * 2,
    tie: Math.abs((a0 + a1) / 2 - (b0 + b1) / 2),
  }
}

/**
 * Where the D-pad goes from `from`: the nearest candidate that way in the same row (left/right) or column (up/down),
 * the one most in line on a tie; up and down may also go to the nearest out of line (a shorter last row, the tabs
 * above a page), left and right never do (the next row isn't "right"). Null when there's nothing that way.
 */
export function nextInDirection<T>(
  from: Box,
  candidates: readonly { box: Box; item: T }[],
  direction: Direction
): T | null {
  const vertical = direction === "up" || direction === "down"
  let best: (Measure & { item: T }) | null = null
  for (const { box, item } of candidates) {
    const m = measure(from, box, direction)
    if (!m || (!m.aligned && !vertical)) continue
    if (
      !best ||
      (m.aligned && !best.aligned) ||
      (m.aligned === best.aligned &&
        (m.score < best.score || (m.score === best.score && m.tie < best.tie)))
    )
      best = { ...m, item }
  }
  return best?.item ?? null
}

// ---- The page --------------------------------------------------------------------------------------------------

const FOCUSABLE =
  'a[href], button, input:not([type="hidden"]), select, textarea, [tabindex]'

const TOOLBAR = "[data-tv-toolbar]"
/** The person's menu in the TV tabs: the toolbars' last stop (the tab bar itself stays out of the D-pad's way). */
const MENU = '[data-tv-toolbar="menu"]'

/** In a page's toolbar (`data-tv-toolbar`: Filter, sort, layout, a group filter, Live TV's views), or the menu. */
export const inToolbar = (el: Element | null) => !!el?.closest(TOOLBAR)
const inMenu = (el: Element | null) => !!el?.closest(MENU)

/**
 * What the D-pad can land on in `scope`: focusable, shown, not disabled, inert or in a `[data-tv-skip]`; the items
 * only (`toolbars` "skip": a toolbar isn't in the D-pad's way, a left stick click goes there, like a game's options),
 * or only what's in the toolbars ("only", while focus is in one; the person's menu counts though the tab bar around
 * it is skipped). Never a tab panel: Base UI makes the open one focusable (the tabs pattern), but it's only the box
 * around its items; on a show's page ↓ landed on a season's whole episode list, and the next ↓, measured from its
 * middle, on the fourth episode (the user's Xbox, 2026-12-04). Nor a notice's own box: only its buttons do something.
 */
export function focusables(
  scope: ParentNode,
  toolbars: "skip" | "only" = "skip"
): HTMLElement[] {
  return Array.from(scope.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(
    (el) =>
      el.tabIndex >= 0 &&
      el.getAttribute("role") !== "tabpanel" &&
      !el.matches("[data-sonner-toast]") &&
      !(el as HTMLButtonElement).disabled &&
      !el.closest("[inert]") &&
      (toolbars === "only"
        ? inToolbar(el)
        : !inToolbar(el) && !el.closest("[data-tv-skip]")) &&
      (el.checkVisibility?.({ visibilityProperty: true }) ??
        el.getClientRects().length > 0) &&
      el.getBoundingClientRect().width > 0
  )
}

/** Where focus may go: inside the dialog or popover it's in, or a modal one that's open, else the whole page. */
export function scopeOf(active: Element | null): ParentNode {
  const popup = active?.closest('[role="dialog"], [role="alertdialog"]')
  if (popup) return popup
  return (
    document.querySelector('[role="dialog"][aria-modal="true"][data-open]') ??
    document.body
  )
}

/** Each row's (`data-tv-row`) last focused element: coming back into a row lands where it was. */
const remembered = new WeakMap<Element, HTMLElement>()

export function rememberFocus(el: Element) {
  for (
    let row = el.closest("[data-tv-row]");
    row;
    row = row.parentElement?.closest("[data-tv-row]") ?? null
  )
    remembered.set(row, el as HTMLElement)
}

/**
 * Entering a row from outside lands on its last focused element, else its `[data-tv-current]` one; a
 * `data-tv-row="current"` row (the TV tabs) always on its current one.
 */
function intoRow(next: HTMLElement, active: Element, allowed: HTMLElement[]) {
  const row = next.closest("[data-tv-row]")
  if (!row || row.contains(active)) return next
  const current = row.querySelector<HTMLElement>("[data-tv-current]")
  const last = remembered.get(row)
  const order =
    row.getAttribute("data-tv-row") === "current"
      ? [current, last]
      : [last, current]
  return (
    order.find((el) => el && el.isConnected && allowed.includes(el)) ?? next
  )
}

export function focusOn(el: HTMLElement) {
  // Onto a text field without the console's keyboard: A opens it (`keyboard.ts`).
  if (isTextField(el)) quiet(el)
  el.focus({ preventScroll: true })
  el.scrollIntoView({ block: "nearest", inline: "nearest" })
}

/**
 * How far one ↑/↓ scrolls a `[data-tv-scroll]` box (a license's text on About → Open-source licenses): 80 % of what
 * it shows, as much as is left; 0 at its end that way (or for ←/→), when the D-pad moves on instead.
 */
export function scrollStep(
  top: number,
  scrollHeight: number,
  clientHeight: number,
  direction: Direction
): number {
  if (direction !== "up" && direction !== "down") return 0
  const room = direction === "down" ? scrollHeight - clientHeight - top : top
  if (room < 1) return 0
  const step = Math.min(room, Math.max(1, Math.round(clientHeight * 0.8)))
  return direction === "down" ? step : -step
}

/** ↑/↓ on a box of long text scroll it until its end; true when it scrolled. */
function scrollWithin(active: Element, direction: Direction): boolean {
  if (!(active instanceof HTMLElement) || !active.matches("[data-tv-scroll]"))
    return false
  const by = scrollStep(
    active.scrollTop,
    active.scrollHeight,
    active.clientHeight,
    direction
  )
  if (by === 0) return false
  active.scrollBy({ top: by, behavior: "instant" })
  return true
}

/** Moves focus one step that way; false when there's nothing there (or nothing focused, then the page's start). */
export function move(direction: Direction): boolean {
  const active = document.activeElement
  if (!active || active === document.body || !active.isConnected)
    return focusStart()
  if (scrollWithin(active, direction)) return true
  const scope = scopeOf(active)
  // In a toolbar the D-pad goes along the page's toolbars (another row of them above or below), never to the items.
  const toolbars =
    scope === document.body && inToolbar(active) ? "only" : "skip"
  const allowed = focusables(scope, toolbars).filter((el) => el !== active)
  const from = active.getBoundingClientRect()
  const nearest = (among: HTMLElement[]) =>
    nextInDirection(
      from,
      among.map((el) => ({ box: el.getBoundingClientRect(), item: el })),
      direction
    )
  // The bars on the screen's edge (the music and radio bar, `data-tv-edge`) sit over the page: from the page, the
  // page's next row comes first (it may be below the fold, behind the bar), the bar only when the page has nothing
  // that way.
  const onEdge = (el: Element) => !!el.closest("[data-tv-edge]")
  const page = onEdge(active) ? allowed : allowed.filter((el) => !onEdge(el))
  const next = nearest(page) ?? (page === allowed ? null : nearest(allowed))
  if (!next)
    return toolbars === "only" && toMenuAndBack(direction, active, allowed)
  focusOn(intoRow(next, active, allowed))
  return true
}

/**
 * Along the toolbars, where nothing lies that way: → from a page's toolbar goes up to the person's menu (in the tabs,
 * above the page), ← from the menu back to the page's last toolbar control. ↑ reaches the menu by itself, and ↓ from
 * it goes to a toolbar below or, with none, back to the item (`TvInput`'s step).
 */
function toMenuAndBack(
  direction: Direction,
  active: Element,
  allowed: HTMLElement[]
): boolean {
  const target =
    direction === "right" && !inMenu(active)
      ? allowed.find((el) => inMenu(el))
      : direction === "left" && inMenu(active)
        ? allowed.filter((el) => !inMenu(el)).at(-1)
        : undefined
  if (!target) return false
  focusOn(target)
  return true
}

/**
 * Focuses where a page starts: the first thing in a `[data-tv-autofocus]` (Play on an item page, a grid's first row),
 * else (unless `onlyMarked`, while the page may still be loading) the first thing in `<main>`. False when nothing's
 * there yet.
 */
export function focusStart(onlyMarked = false): boolean {
  const allowed = focusables(scopeOf(null))
  const start =
    allowed.find((el) => el.closest("[data-tv-autofocus]")) ??
    (onlyMarked
      ? undefined
      : (allowed.find((el) => el.closest("main")) ?? allowed[0]))
  if (!start) return false
  focusOn(start)
  return true
}

/** The item focus was on before the toolbar took it, to go back to. */
let beforeToolbar: HTMLElement | null = null

/**
 * Into the page's toolbar (a left stick click): focus on its first control, remembering the item; out again when it's
 * already there. A page without one (Home) goes to the person's menu, the toolbars' last stop. False when there's
 * neither.
 */
export function toggleToolbar(): boolean {
  const active = document.activeElement
  if (inToolbar(active)) {
    leaveToolbar()
    return true
  }
  const stops = focusables(document.body, "only")
  const first =
    stops.find((el) => el.closest("main")) ?? stops.find((el) => inMenu(el))
  if (!first) return false
  beforeToolbar = active instanceof HTMLElement ? active : null
  focusOn(first)
  return true
}

/** Back from the toolbar to the item it was entered from (else the page's start). */
export function leaveToolbar() {
  const back = beforeToolbar
  beforeToolbar = null
  if (back && back.isConnected && !inToolbar(back)) focusOn(back)
  else focusStart()
}

/**
 * About a screenful up or down (LT/RT): as many steps as the focused item's rows fit in 80 % of the window, so long
 * grids go quickly.
 */
export function movePage(direction: "up" | "down") {
  const active = document.activeElement
  if (!active || active === document.body) return focusStart()
  const rowHeight = Math.max(1, active.getBoundingClientRect().height)
  const steps = Math.max(1, Math.round((window.innerHeight * 0.8) / rowHeight))
  for (let i = 0; i < steps && move(direction); i++);
  return true
}
