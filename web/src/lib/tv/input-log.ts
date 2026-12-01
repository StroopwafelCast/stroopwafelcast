import type { AnyRouter } from "@tanstack/react-router"

/**
 * Dev only: the TV input log (M20, the Xbox's controller). Everything the page gets from a controller, keys, the
 * pointer, focus and navigation is posted to the dev server (`vite-tv-log.ts`), which writes it to
 * `data/tv-input.log`, so what Edge on the Xbox sends can be read there while someone presses its buttons. On while
 * `/tv-test` is open, and in the whole app on a device where it says so ("Log in the app too"). The dev server also hands the
 * page a line to show (what to press) and commands to run (an address change, a title change…).
 */

const FLAG = "stroopwafelcast.tv.log"
export const TEST_PAGE = "/tv-test"

type Fields = Record<string, unknown>

let router: AnyRouter | null = null
let on = false
let queue: Fields[] = []
const session = Math.random().toString(36).slice(2, 6)
let overlay: HTMLDivElement | null = null
let promptText = ""
const shown: string[] = []

const testPage = () => router?.state.location.pathname === TEST_PAGE

export function inputLogOn() {
  return on
}

export function setInputLogFlag(value: boolean) {
  try {
    if (value) localStorage.setItem(FLAG, "1")
    else localStorage.removeItem(FLAG)
  } catch {
    // Private mode.
  }
  update()
}

export const inputLogFlagged = () => flagged()

const flagged = () => {
  try {
    return localStorage.getItem(FLAG) === "1"
  } catch {
    return false
  }
}

/** One event (nothing while the log is off). */
export function tvLog(
  type: string,
  fields: Fields = {},
  when = { t: performance.now(), at: Date.now() }
) {
  if (!on) return
  const event = { type, t: Math.round(when.t), at: when.at, ...fields }
  queue.push(event)
  if (!["pointermove", "wheel", "resize"].includes(type)) {
    shown.unshift(
      `${type} ${Object.entries(fields)
        .filter(([, v]) => v !== undefined && v !== "" && v !== null)
        .map(
          ([k, v]) => `${k}=${typeof v === "string" ? v : JSON.stringify(v)}`
        )
        .join(" ")}`.slice(0, 120)
    )
    shown.length = Math.min(shown.length, 6)
    draw()
  }
}

/** An element in a few words: `a[href=/items/…] "Skyfall"`. */
export function describe(target: EventTarget | null): string {
  if (target === window) return "window"
  if (target === document) return "document"
  if (!(target instanceof Element)) return String(target)
  const parts = [target.tagName.toLowerCase()]
  const attr = (name: string) => target.getAttribute(name)
  if (target.id) parts.push(`#${target.id}`)
  for (const name of [
    "role",
    "href",
    "data-testid",
    "data-tv-autofocus",
    "data-player-play",
  ]) {
    const value = attr(name)
    if (value !== null) parts.push(`[${name}${value ? `=${value}` : ""}]`)
  }
  if (target === document.body || target === document.documentElement)
    return parts.join("")
  const label =
    attr("aria-label") ??
    attr("title") ??
    (target.textContent ?? "").trim().replace(/\s+/g, " ")
  return `${parts.join("")}${label ? ` "${label.slice(0, 40)}"` : ""}`
}

function draw() {
  if (!overlay) return
  overlay.replaceChildren()
  const big = testPage()
  const prompt = document.createElement("div")
  prompt.textContent = promptText || "…"
  prompt.style.cssText = `color:#fde047;font-weight:700;font-size:${big ? 2.6 : 1.4}vw`
  const status = document.createElement("div")
  status.textContent = `Input log ${session} · ${document.hasFocus() ? "page has focus" : "page has NO focus"}`
  status.style.cssText = "color:#a3a3a3;font-size:0.8vw;margin-top:0.3vw"
  overlay.append(prompt, status)
  for (const text of shown.slice(0, big ? 6 : 3)) {
    const row = document.createElement("div")
    row.textContent = text
    row.style.cssText = `color:#e5e5e5;font:${big ? 0.9 : 0.7}vw ui-monospace,monospace;white-space:nowrap;overflow:hidden;text-overflow:ellipsis`
    overlay.append(row)
  }
}

let flushTimer = 0
let pollTimer = 0
let padFrame = 0
let lastCommandId: string | null = null

async function flush(beacon = false) {
  if (!queue.length) return
  const body = JSON.stringify({ session, events: queue })
  queue = []
  if (beacon && navigator.sendBeacon) {
    navigator.sendBeacon("/__tvlog", body)
    return
  }
  try {
    await fetch("/__tvlog", { method: "POST", body, keepalive: true })
  } catch {
    // The dev server is away: those are lost.
  }
}

async function poll() {
  try {
    const answer = (await (
      await fetch("/__tvlog/prompt", { cache: "no-store" })
    ).json()) as { prompt: string; commandId: string; command: string }
    if (answer.prompt !== promptText) {
      promptText = answer.prompt
      draw()
    }
    if (lastCommandId === null) lastCommandId = answer.commandId
    else if (answer.commandId && answer.commandId !== lastCommandId) {
      lastCommandId = answer.commandId
      run(answer.command)
    }
  } catch {
    // Next time.
  }
}

/** A command from the dev server: things that might make Edge leave its game controls, and ways around. */
function run(command: string) {
  const [name, ...rest] = command.split(" ")
  const arg = rest.join(" ")
  tvLog("remote", { command })
  switch (name) {
    case "pushState":
      history.pushState({ test: Date.now() }, "", arg || location.href)
      break
    case "replaceState":
      history.replaceState(history.state, "", arg || location.href)
      break
    case "hash":
      location.hash = arg || String(Date.now())
      break
    case "navigate":
      void router?.navigate({ to: arg || "/" } as never)
      break
    case "title":
      document.title = arg || `Test ${Date.now()}`
      break
    case "focus": {
      const el = document.querySelector<HTMLElement>(arg)
      el?.focus()
      break
    }
    case "blur":
      ;(document.activeElement as HTMLElement | null)?.blur()
      break
    case "reload":
      void flush(true)
      location.reload()
      break
    case "stop":
      setInputLogFlag(false)
      break
  }
}

/** The controller as the Gamepad API gives it: every button and axis change, and pads appearing or going. */
const pads = new Map<number, { buttons: boolean[]; axes: number[] }>()
let padList = ""
function readPads() {
  padFrame = requestAnimationFrame(readPads)
  const list = [...(navigator.getGamepads?.() ?? [])].filter(
    (p): p is Gamepad => !!p
  )
  const ids = list
    .map((p) => `${p.index}:${p.connected ? "" : "(not connected) "}${p.id}`)
    .join(", ")
  if (ids !== padList) {
    tvLog("pads", { now: ids || "none", was: padList || "none" })
    padList = ids
  }
  for (const pad of list) {
    const was = pads.get(pad.index) ?? { buttons: [], axes: [] }
    const buttons = pad.buttons.map((b) => b.pressed)
    buttons.forEach((pressed, i) => {
      if (pressed !== (was.buttons[i] ?? false))
        tvLog(pressed ? "pad-down" : "pad-up", {
          pad: pad.index,
          button: i,
          value: Math.round(pad.buttons[i].value * 100) / 100,
        })
    })
    const axes = pad.axes.map((a) => (a > 0.5 ? 1 : a < -0.5 ? -1 : 0))
    axes.forEach((dir, i) => {
      if (dir !== (was.axes[i] ?? 0))
        tvLog("pad-axis", { pad: pad.index, axis: i, dir })
    })
    pads.set(pad.index, { buttons, axes })
  }
}

function update() {
  const want = testPage() || flagged()
  if (want === on) {
    draw()
    return
  }
  on = want
  if (on) {
    overlay = document.createElement("div")
    overlay.setAttribute("aria-hidden", "true")
    overlay.style.cssText =
      "position:fixed;left:1vw;bottom:1vw;z-index:2147483647;max-width:60vw;padding:0.6vw 0.9vw;border-radius:0.5vw;background:rgba(0,0,0,0.85);pointer-events:none"
    document.body.append(overlay)
    start()
    flushTimer = window.setInterval(() => void flush(), 250)
    pollTimer = window.setInterval(() => void poll(), 1000)
    void poll()
    padFrame = requestAnimationFrame(readPads)
    draw()
  } else {
    tvLog("log-off")
    void flush()
    overlay?.remove()
    overlay = null
    window.clearInterval(flushTimer)
    window.clearInterval(pollTimer)
    cancelAnimationFrame(padFrame)
  }
}

function start() {
  const nav = navigator as Navigator & {
    gamepadInputEmulation?: unknown
    userAgentData?: {
      getHighEntropyValues(hints: string[]): Promise<Record<string, unknown>>
    }
  }
  tvLog("start", {
    ua: navigator.userAgent,
    page: router?.state.location.href,
    address: location.href,
    view: `${innerWidth}x${innerHeight}@${devicePixelRatio}`,
    tv: document.documentElement.classList.contains("tv"),
    tvSetting: localStorage.getItem("stroopwafelcast.tv") ?? "auto",
    xbox: localStorage.getItem("stroopwafelcast.tv.xbox"),
    byPad: localStorage.getItem("stroopwafelcast.tv.pad"),
    gamepadInputEmulation:
      "gamepadInputEmulation" in nav
        ? String(nav.gamepadInputEmulation)
        : "absent",
    focus: document.hasFocus(),
    visibility: document.visibilityState,
    historyLength: history.length,
  })
  void nav.userAgentData
    ?.getHighEntropyValues(["model", "platform", "platformVersion"])
    .then((hints) => tvLog("hints", hints))
    .catch((e: unknown) => tvLog("hints", { error: String(e) }))
}

let throttled = new Map<string, number>()
const every = (type: string, ms: number) => {
  const now = performance.now()
  if (now - (throttled.get(type) ?? -Infinity) < ms) return false
  throttled.set(type, now)
  return true
}

/** Installs the listeners (they do nothing while the log is off). Before anything else listens, so it sees all. */
export function startInputLog(app: AnyRouter) {
  router = app
  throttled = new Map()
  const opts = { capture: true, passive: true }

  const onKey = (e: KeyboardEvent) => {
    if (!on) return
    const fields = {
      key: e.key,
      code: e.code,
      keyCode: e.keyCode,
      repeat: e.repeat || undefined,
      trusted: e.isTrusted,
      target: describe(e.target),
    }
    // Whether someone took it is known once it has been dispatched.
    const when = { t: e.timeStamp, at: Date.now() }
    setTimeout(() =>
      tvLog(e.type, { ...fields, prevented: e.defaultPrevented }, when)
    )
  }
  window.addEventListener("keydown", onKey, true)
  window.addEventListener("keyup", onKey, true)

  for (const type of [
    "pointerdown",
    "pointerup",
    "click",
    "contextmenu",
    "auxclick",
  ] as const)
    window.addEventListener(
      type,
      (e) => {
        if (!on) return
        const p = e as PointerEvent
        tvLog(type, {
          pointer: p.pointerType,
          button: p.button,
          x: Math.round(p.clientX),
          y: Math.round(p.clientY),
          trusted: e.isTrusted,
          target: describe(e.target),
        })
      },
      opts
    )
  window.addEventListener(
    "pointermove",
    (e) => {
      if (on && every("pointermove", 400))
        tvLog("pointermove", {
          pointer: e.pointerType,
          x: Math.round(e.clientX),
          y: Math.round(e.clientY),
        })
    },
    opts
  )
  window.addEventListener(
    "wheel",
    (e) => {
      if (on && every("wheel", 400))
        tvLog("wheel", { dy: Math.round(e.deltaY), dx: Math.round(e.deltaX) })
    },
    opts
  )
  document.addEventListener(
    "focusin",
    (e) => {
      if (on) tvLog("focusin", { target: describe(e.target) })
    },
    true
  )
  window.addEventListener("focus", (e) => {
    if (on && e.target === window) tvLog("window-focus")
    draw()
  })
  window.addEventListener("blur", (e) => {
    if (on && e.target === window) tvLog("window-blur")
    draw()
  })
  document.addEventListener("visibilitychange", () => {
    if (on) tvLog("visibility", { state: document.visibilityState })
  })
  window.addEventListener("pagehide", (e) => {
    if (!on) return
    tvLog("pagehide", { persisted: e.persisted })
    void flush(true)
  })
  window.addEventListener("pageshow", (e) => {
    if (on) tvLog("pageshow", { persisted: e.persisted })
  })
  window.addEventListener("popstate", (e) => {
    if (on)
      tvLog("popstate", {
        state: JSON.stringify(e.state)?.slice(0, 80),
        address: location.href,
      })
  })
  window.addEventListener("hashchange", () => {
    if (on) tvLog("hashchange", { address: location.href })
  })
  window.addEventListener("resize", () => {
    if (on && every("resize", 500))
      tvLog("resize", { view: `${innerWidth}x${innerHeight}` })
  })
  document.addEventListener("fullscreenchange", () => {
    if (on) tvLog("fullscreen", { on: !!document.fullscreenElement })
  })
  window.addEventListener("gamepadconnected", (e) => {
    if (!on) return
    const pad = e.gamepad
    tvLog("gamepadconnected", {
      index: pad.index,
      id: pad.id,
      mapping: pad.mapping,
      buttons: pad.buttons.length,
      axes: pad.axes.length,
    })
  })
  window.addEventListener("gamepaddisconnected", (e) => {
    if (on)
      tvLog("gamepaddisconnected", { index: e.gamepad.index, id: e.gamepad.id })
  })
  window.addEventListener("error", (e) => {
    if (on) tvLog("error", { message: e.message })
  })
  window.addEventListener("unhandledrejection", (e) => {
    if (on) tvLog("rejection", { reason: String(e.reason) })
  })

  // History calls (none in TV mode's memory history) and title changes: what might make Edge leave game controls.
  for (const name of ["pushState", "replaceState"] as const) {
    const original = history[name].bind(history)
    history[name] = (
      data: unknown,
      unused: string,
      url?: string | URL | null
    ) => {
      tvLog(`history.${name}`, { url: url ? String(url) : undefined })
      original(data, unused, url)
    }
  }
  new MutationObserver(() => {
    if (on) tvLog("title", { title: document.title })
  }).observe(document.head, {
    subtree: true,
    childList: true,
    characterData: true,
  })

  app.subscribe("onResolved", (e) => {
    update()
    if (on)
      tvLog("route", {
        to: e.toLocation.href,
        from: e.fromLocation?.href,
      })
  })
  update()
}
