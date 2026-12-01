import { useSyncExternalStore } from "react"

/**
 * TV mode (M20): the 10-foot layout driven by a game controller or a remote. "auto" (the default) is on in Edge on
 * Xbox, and turns to "on" at the first controller press; "on" and "off" are this device's choice (the TV layout switch
 * in the user menu).
 */
export type TvSetting = "auto" | "on" | "off"

const KEY = "stroopwafelcast.tv"
const CHANGED = "stroopwafelcast:tv"
/** TV mode was switched on or off on this page (the menu, a controller's first press, the Xbox found out). */
export const TV_CHANGED_EVENT = CHANGED

/** TV mode was turned on by a controller's press (on plain http an Xbox can't be told otherwise). */
const PAD_KEY = "stroopwafelcast.tv.pad"

export function turnedOnByPad() {
  try {
    return localStorage.getItem(PAD_KEY) === "1"
  } catch {
    return false
  }
}

/** A controller's press while TV mode is automatic: on, for this device. */
export function turnOnByPad() {
  try {
    localStorage.setItem(PAD_KEY, "1")
  } catch {
    // Private mode: for this visit only.
  }
  setTvOn(true)
}

/** This browser said it runs on an Xbox (its client hints' model), remembered so the next start knows at once. */
const XBOX_KEY = "stroopwafelcast.tv.xbox"

function saidXbox() {
  try {
    return localStorage.getItem(XBOX_KEY) === "1"
  } catch {
    return false
  }
}

/**
 * On an Xbox: Edge there says "Windows" in its user agent like a PC (seen on the user's Xbox, 2026-11-25: Edge 150),
 * only its client hints' model says "Xbox" (`detectXbox`); an Xbox app's WebView2 is told to put "Xbox" in its user
 * agent.
 */
export function isXbox(userAgent: string = navigator.userAgent) {
  return /\bXbox\b/i.test(userAgent) || saidXbox()
}

/**
 * The Xbox app (StroopwafelCast/stroopwafelcast-xbox, docs/xbox-app.md): its WebView2 adds "Xbox StroopwafelCastXbox/<version>" to the user agent.
 * There the controller comes as keys, the page fills the screen already, and the server can be changed.
 */
export function inXboxApp(userAgent: string = navigator.userAgent) {
  return /\bStroopwafelCastXbox\//.test(userAgent)
}

type WebViewWindow = Window & {
  chrome?: { webview?: { postMessage(message: string): void } }
}

/** Asks the Xbox app for its server address page (the web message `MainPage` waits for). */
export function changeServer() {
  const host = (window as WebViewWindow).chrome?.webview
  host?.postMessage("change-server")
}

/**
 * Asks the browser's client hints for its model (Edge on Xbox: "Xbox") and remembers the answer for this device. Only
 * on HTTPS (client hints need a secure page); on plain http the first controller press turns TV mode on instead
 * (`TvInput`).
 */
export async function detectXbox() {
  const hints = (
    navigator as Navigator & {
      userAgentData?: {
        getHighEntropyValues(hints: string[]): Promise<{ model?: string }>
      }
    }
  ).userAgentData
  if (!hints) return
  try {
    const xbox = (await hints.getHighEntropyValues(["model"])).model === "Xbox"
    if (xbox === saidXbox()) return
    if (xbox) localStorage.setItem(XBOX_KEY, "1")
    else localStorage.removeItem(XBOX_KEY)
  } catch {
    return
  }
  applyTvClass()
  window.dispatchEvent(new Event(CHANGED))
}

export function tvSetting(): TvSetting {
  try {
    const value = localStorage.getItem(KEY)
    return value === "on" || value === "off" ? value : "auto"
  } catch {
    return "auto"
  }
}

export function tvOn(
  setting: TvSetting = tvSetting(),
  userAgent: string = navigator.userAgent
) {
  return setting === "on" || (setting === "auto" && isXbox(userAgent))
}

/** The `tv` class on <html> switches the layout's CSS (the `tv:` variant); set at startup and on every change. */
export function applyTvClass() {
  document.documentElement.classList.toggle("tv", tvOn())
}

export function setTvOn(on: boolean) {
  // Back to automatic when that already gives what was asked (an Xbox turned on again, a computer turned off).
  const value: TvSetting = on === isXbox() ? "auto" : on ? "on" : "off"
  try {
    if (value === "auto") localStorage.removeItem(KEY)
    else localStorage.setItem(KEY, value)
  } catch {
    // Private mode: for this visit only.
  }
  applyTvClass()
  window.dispatchEvent(new Event(CHANGED))
}

function subscribe(onChange: () => void) {
  window.addEventListener(CHANGED, onChange)
  window.addEventListener("storage", onChange)
  return () => {
    window.removeEventListener(CHANGED, onChange)
    window.removeEventListener("storage", onChange)
  }
}

/** Whether this device shows the TV layout. */
export function useTv() {
  return useSyncExternalStore(subscribe, () => tvOn())
}

/**
 * How much bigger the TV layout draws than desktop: its root font size over 16 px (rem sizes follow it by
 * themselves; sizes the code computes in pixels multiply by this).
 */
export function uiScale() {
  if (typeof document === "undefined") return 1
  const size = parseFloat(getComputedStyle(document.documentElement).fontSize)
  return size > 0 ? size / 16 : 1
}

function subscribeScale(onChange: () => void) {
  const off = subscribe(onChange)
  window.addEventListener("resize", onChange)
  return () => {
    off()
    window.removeEventListener("resize", onChange)
  }
}

/** `uiScale()` as state: 1 outside TV mode; follows the window's size in it. */
export function useUiScale() {
  return useSyncExternalStore(subscribeScale, () => (tvOn() ? uiScale() : 1))
}

/**
 * Posters and cards in TV mode are a bit smaller than the text's scale (the user's call, 2026-11-25: at the text's
 * scale a 1440p screen showed one and a half rows of posters).
 */
export const TV_CARD_SHRINK = 0.7

/** `useUiScale()` for the width of posters and cards: smaller in TV mode, so more of them fit. */
export function useCardScale() {
  const scale = useUiScale()
  return scale === 1 ? 1 : scale * TV_CARD_SHRINK
}
