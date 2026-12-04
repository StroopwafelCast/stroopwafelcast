import { useEffect, useState } from "react"
import { useRouter, useRouterState } from "@tanstack/react-router"
import {
  arrowDirection,
  gamepadKeyCommand,
  HOLD_EVENT,
  HOLD_MS,
  isDirection,
  KEY_OF,
  SEARCH_EVENT,
  type Command,
  type Direction,
} from "@/lib/tv/commands"
import { GamepadRepeater, heldCommands, HOLDS } from "@/lib/tv/gamepad"
import { holdEnded, holdStarted } from "@/lib/tv/hold"
import { TEST_PAGE, tvLog } from "@/lib/tv/input-log"
import { isTextField, nextField, openKeyboard } from "@/lib/tv/keyboard"
import {
  focusOn,
  focusStart,
  inToolbar,
  leaveToolbar,
  move,
  movePage,
  rememberFocus,
  toggleToolbar,
} from "@/lib/tv/spatial"
import { click } from "@/lib/tv/sounds"
import {
  inXboxApp,
  isXbox,
  turnedOnByPad,
  turnOnByPad,
  tvSetting,
  useTv,
} from "@/lib/tv/tv-mode"

/** LB/RB that nothing else took (the players use them) step through the TV layout's tabs. */
export const TAB_STEP_EVENT = "stroopwafelcast:tv-tab"

/**
 * The link focused on each page when it was left, or START for the page's start (`data-tv-autofocus`), by history entry:
 * Back (or Forward) comes back to it, a new visit to the same page starts afresh (by URL, the creator's name a show was
 * left by stayed focused every later time it was opened: the user's Xbox, 2026-12-04). The last LEFT_AT entries.
 */
const leftAt = new Map<string, string>()
const START = "@start"
const LEFT_AT = 200

/** A press that came both from the controller and as a key within this long is one press. */
const DUPLICATE_MS = 150

/** Focus that moves within this long of a D-pad press (or LT/RT, a left stick click) clicks (`click`). */
const CLICK_MS = 200

/** What moves the focus around, and clicks when it does. */
const moves = (command: Command) =>
  isDirection(command) ||
  command === "pageUp" ||
  command === "pageDown" ||
  command === "options"

/**
 * Edge's game controls send the controller as keys too (keyCode 195–218), its browsing controls the D-pad as arrows
 * and A as a click at the cursor; Y, LB and RB keep their codes in both (198, 200, 199). Once a device has sent the
 * former (an Xbox known as one: at once), what comes tells which controls are on.
 */
const BROWSING_TOO = new Set([198, 199, 200])
let controllerKeys = isXbox() || turnedOnByPad()

/** Events this layer dispatched itself, so its own key listener leaves them alone. */
const ours = new WeakSet<Event>()

/** A popup is open (menu, dialog, popover, list): back closes it, it doesn't leave the page. */
const popupOpen = () =>
  document.querySelector(
    '[data-open]:is([role="menu"], [role="dialog"], [role="alertdialog"], [role="listbox"])'
  ) !== null

const typing = () => {
  const el = document.activeElement
  return (
    el instanceof HTMLInputElement ||
    el instanceof HTMLTextAreaElement ||
    (el instanceof HTMLElement && el.isContentEditable)
  )
}

/**
 * What A presses by clicking (a synthetic Enter doesn't click the way a real one does). A text field isn't clicked:
 * that doesn't bring up the console's keyboard in the Xbox app (`openKeyboard`).
 */
const CLICKABLE =
  'a[href], button, input, textarea, select, [role="button"], [role="menuitem"], [role="menuitemradio"], [role="menuitemcheckbox"], [role="option"], [role="tab"], [role="checkbox"], [role="switch"], [role="link"], summary'

/** What A only clicks, without the Enter first: Enter on these sends their form. */
const TOGGLES =
  'input[type="checkbox"], input[type="radio"], [role="checkbox"], [role="switch"], [role="radio"]'

/**
 * TV mode's input (M20): the controller through the Gamepad API (Edge on Xbox once "Use game controls" is on) and the
 * keys a remote or an Xbox app's WebView2 sends become the same commands; each is an ordinary key on the focused
 * element first (so the players, menus and the DVD menu handle it as they do a keyboard's), and what nobody took
 * moves focus (spatial navigation), clicks, goes back or opens the focused item's menu.
 */
export function TvInput() {
  const tv = useTv()
  // The controller test page (dev only) shows what the browser does by itself.
  const testPage = useRouterState({
    select: (s) => s.location.pathname === TEST_PAGE,
  })
  // Not in TV mode yet (an Xbox on plain http can't be told from a PC): a controller press while it's automatic turns
  // it on, and it stays on for this device (the TV layout switch turns it off for good).
  useEffect(() => {
    if (tv || testPage) return
    const onPad = () => {
      if (tvSetting() === "auto") turnOnByPad()
    }
    window.addEventListener("gamepadconnected", onPad)
    return () => window.removeEventListener("gamepadconnected", onPad)
  }, [tv, testPage])
  return tv && !testPage ? <TvInputOn /> : null
}

function TvInputOn() {
  const router = useRouter()
  const [padSeen, setPadSeen] = useState(false)

  useEffect(() => {
    const back = () => {
      if (router.state.location.pathname === "/") return
      if (router.history.canGoBack()) router.history.back()
      else void router.navigate({ to: "/" })
    }

    const openMenu = (target: HTMLElement) => {
      const r = target.getBoundingClientRect()
      const menu = new MouseEvent("contextmenu", {
        bubbles: true,
        cancelable: true,
        button: 2,
        clientX: r.left + r.width / 2,
        clientY: r.top + r.height / 2,
      })
      target.dispatchEvent(menu)
      if (menu.defaultPrevented) return
      // No menu of its own: the ⋯ button of the row or card it's in.
      target
        .closest("li, [role='listitem'], [data-tv-row] > *")
        ?.querySelector<HTMLElement>("[data-tv-more]")
        ?.click()
    }

    // B nobody took: out of the toolbar, else back a page. A direction nobody took: a step, and ↓ past the last
    // toolbar back to the items.
    const goBack = (from: Element | null) => {
      if (inToolbar(from)) leaveToolbar()
      else back()
    }
    const step = (direction: Direction, from: Element | null) => {
      if (!move(direction) && direction === "down" && inToolbar(from))
        leaveToolbar()
    }

    // The D-pad's click: focus that moves right after a press that moves it, whoever moved it (spatial navigation, a
    // menu's own arrow keys, the player's controls coming up on Play). A press that goes nowhere is silent.
    let movedAt = -Infinity
    const moving = (command: Command) => {
      if (moves(command)) movedAt = performance.now()
    }

    const perform = (command: Command, from: "pad" | "key") => {
      tvLog("command", { command, from })
      moving(command)
      switch (command) {
        case "search": // a tap of Y
          window.dispatchEvent(new Event(SEARCH_EVENT))
          return
        case "hold": // Y held: the player's Skip intro
          window.dispatchEvent(new Event(HOLD_EVENT))
          return
        case "options": // a left stick click
          toggleToolbar()
          return
        case "pageUp":
        case "pageDown":
          movePage(command === "pageUp" ? "up" : "down")
          return
      }
      const active = document.activeElement
      const target =
        active instanceof HTMLElement && active.isConnected
          ? active
          : document.body
      const popup = popupOpen()
      // A ticks a checkbox, switch or radio button the way a click does: Enter on one sends its form (Base UI does as
      // the browser does: A on the sign-in page's "Keep me signed in" asked for the username, the user's Xbox,
      // 2026-12-04).
      if (!(command === "select" && target.matches(TOGGLES))) {
        const key = new KeyboardEvent("keydown", {
          ...KEY_OF[command],
          bubbles: true,
          cancelable: true,
        })
        ours.add(key)
        target.dispatchEvent(key)
        if (key.defaultPrevented) return
      }
      if (isDirection(command)) {
        step(command, target)
        return
      }
      switch (command) {
        case "select":
          if (target === document.body) focusStart()
          else if (isTextField(target)) openKeyboard(target)
          else if (target.matches(CLICKABLE)) target.click()
          break
        case "back":
          if (!popup) goBack(target)
          break
        case "more":
          if (target !== document.body) openMenu(target)
          break
        case "previous":
        case "next":
          window.dispatchEvent(
            new CustomEvent(TAB_STEP_EVENT, {
              detail: command === "next" ? 1 : -1,
            })
          )
          break
      }
    }

    // Keys: an Xbox app's controller keys become commands; ordinary keys reach their handlers, and arrows, Escape and
    // Backspace nobody took move focus or go back, once every handler has had them.
    // Y and ≡ as keys are told tap from hold by their keyup, as the pad's are by their release (`HOLDS`).
    const taps = new Map<Command, { timer: number; fired: boolean }>()

    // Edge on the Xbox, with game controls on, gives the page a press twice: through the Gamepad API and as a key (the
    // D-pad as arrows: every press moved two items, the user's Xbox, 2026-11-25). Whichever comes first acts; the same
    // command from the other within DUPLICATE_MS is dropped (a key before any handler sees it: in the capture phase).
    const recent = new Map<Command, { at: number; from: "pad" | "key" }>()
    const keyCommand = (e: KeyboardEvent): Command | null =>
      gamepadKeyCommand(e) ??
      arrowDirection(e.key) ??
      (e.key === "Enter" ? "select" : e.key === "Escape" ? "back" : null)
    const onKeyCapture = (e: KeyboardEvent) => {
      if (!e.isTrusted || ours.has(e)) return
      const command = keyCommand(e)
      if (!command) return
      const now = performance.now()
      const last = recent.get(command)
      if (last?.from === "pad" && now - last.at < DUPLICATE_MS) {
        tvLog("duplicate", {
          command,
          from: "key",
          after: Math.round(now - last.at),
        })
        e.preventDefault()
        e.stopImmediatePropagation()
        return
      }
      recent.set(command, { at: now, from: "key" })
      moving(command)
    }
    // The same for a command decided later (a tap, on release): the first source to decide it acts.
    const first = (command: Command, from: "pad" | "key", now: number) => {
      const last = recent.get(command)
      if (last && last.from !== from && now - last.at < DUPLICATE_MS) {
        tvLog("duplicate", { command, from, after: Math.round(now - last.at) })
        return false
      }
      recent.set(command, { at: now, from })
      return true
    }
    window.addEventListener("keydown", onKeyCapture, true)

    const onKeyDown = (e: KeyboardEvent) => {
      if (ours.has(e)) return
      // Enter on the console's keyboard: on to the form's next field and its keyboard; from the last, the form is sent.
      if (
        e.key === "Enter" &&
        e.isTrusted &&
        !e.isComposing &&
        !e.defaultPrevented &&
        isTextField(e.target)
      ) {
        const next = nextField(e.target)
        if (next) {
          e.preventDefault()
          openKeyboard(next)
        }
        return
      }
      const pad = gamepadKeyCommand(e)
      if (pad) {
        // ≡ isn't prevented: holding it is how Edge's own menu comes up, to leave the game controls (prevented, it
        // only opened the item's menu, the user's Xbox, 2026-11-25).
        if (pad !== "more") {
          e.preventDefault()
          e.stopImmediatePropagation()
        }
        if (!(pad in HOLDS)) perform(pad, "key")
        else if (!e.repeat && !taps.has(pad)) {
          if (pad === "search") holdStarted(performance.now())
          const tap = { timer: 0, fired: false }
          tap.timer = window.setTimeout(() => {
            tap.fired = true
            if (pad === "search") holdEnded()
            const hold = HOLDS[pad]
            if (hold && first(hold, "key", performance.now()))
              perform(hold, "key")
          }, HOLD_MS)
          taps.set(pad, tap)
        }
        return
      }
      if (e.ctrlKey || e.metaKey || e.altKey) return
      const direction = arrowDirection(e.key)
      const backKey =
        e.key === "Escape" ||
        e.key === "BrowserBack" ||
        (e.key === "Backspace" && !typing())
      if (!direction && !backKey) return
      if (direction && typing()) return
      const popup = popupOpen()
      const from = document.activeElement
      setTimeout(() => {
        if (e.defaultPrevented) return
        if (direction) step(direction, from)
        else if (!popup) goBack(from)
      })
    }
    const onKeyUp = (e: KeyboardEvent) => {
      const pad = gamepadKeyCommand(e)
      const tap = pad && taps.get(pad)
      if (!pad || !tap) return
      window.clearTimeout(tap.timer)
      taps.delete(pad)
      if (tap.fired) return
      if (pad === "search") holdEnded()
      if (first(pad, "key", performance.now())) perform(pad, "key")
    }
    window.addEventListener("keydown", onKeyDown)
    window.addEventListener("keyup", onKeyUp)

    // The TV layout fills the screen (the user's ask, 2026-11-25): full screen at the first key or click (a page may
    // only ask right after one; a press read through the Gamepad API isn't one, but Edge sends each as a key too), and
    // again at the next one after it was left. On a device whose controller comes as keys (Edge's game controls), only
    // those keys ask, and Edge's browsing controls (the D-pad as arrows, A a click at the cursor) leave it: the game
    // controls were left, and the full screen goes with them (the user's ask). The Xbox app fills the screen already.
    const fill = (e: Event) => {
      if (!e.isTrusted || !document.fullscreenEnabled || inXboxApp()) return
      const key = e instanceof KeyboardEvent ? e : null
      const game =
        !!key &&
        gamepadKeyCommand(key) !== null &&
        !BROWSING_TOO.has(key.keyCode)
      if (game) controllerKeys = true
      if (controllerKeys && !game) {
        const browsing = key
          ? arrowDirection(key.key) !== null
          : e instanceof PointerEvent && e.pointerType === "mouse"
        if (browsing) leaveFullscreen()
        return
      }
      if (document.fullscreenElement) return
      document.documentElement
        .requestFullscreen({ navigationUI: "hide" })
        .catch(() => {})
    }
    const leaveFullscreen = () => {
      if (document.fullscreenElement) document.exitFullscreen().catch(() => {})
    }
    // Edge may also say the controller went (leaving its game controls, or one switched off).
    const onPadGone = () => {
      if (controllerKeys) leaveFullscreen()
    }
    window.addEventListener("keydown", fill, true)
    window.addEventListener("click", fill, true)
    window.addEventListener("gamepaddisconnected", onPadGone)

    // The controller, read every frame while the page shows.
    const repeater = new GamepadRepeater()
    let holding: number | null = null
    let frame = 0
    const poll = (now: number) => {
      frame = requestAnimationFrame(poll)
      const held = new Set<Command>()
      for (const pad of navigator.getGamepads?.() ?? []) {
        if (!pad?.connected) continue
        for (const command of heldCommands(pad.buttons, pad.axes))
          held.add(command)
      }
      if (held.size) setPadSeen(true)
      const commands = repeater.step(held, now)
      // The Xbox's guide (or another window) over the page has the controller, but Edge still reports its presses to
      // the page: they're left alone until the page has the focus again, and a button still held then doesn't count
      // (the repeater has seen it pressed).
      if (!document.hasFocus()) {
        if (holding !== null) {
          holding = null
          holdEnded()
        }
        return
      }
      // Y down: what it holds for fills up (the player's Skip intro, a toolbar's Y).
      const since = repeater.holding
      if (since !== holding) {
        holding = since
        if (since === null) holdEnded()
        else holdStarted(since)
      }
      for (const command of commands)
        if (first(command, "pad", now)) perform(command, "pad")
    }
    frame = requestAnimationFrame(poll)

    // Remember each row's place, and start each page focused (once its content is there): where it was when the page
    // was left (Back from a film lands on its card again), else the page's start.
    const onFocusIn = (e: FocusEvent) => {
      if (e.target instanceof Element) rememberFocus(e.target)
      if (performance.now() - movedAt < CLICK_MS) click()
    }
    document.addEventListener("focusin", onFocusIn)
    // The history entry (each push gets a new key; Back and Forward return to the entry with its key).
    const entry = () => {
      const { state, href } = router.state.location
      return state.__TSR_key ?? state.key ?? href
    }
    const onLeave = () => {
      const active = document.activeElement
      // The page's start (Play, which may be Resume by the time Back comes here) is remembered as that.
      const href = !active?.closest("main")
        ? null
        : active.hasAttribute("data-tv-autofocus")
          ? START
          : active.getAttribute("href")
      const at = entry()
      leftAt.delete(at)
      if (href) leftAt.set(at, href)
      for (const old of leftAt.keys()) {
        if (leftAt.size <= LEFT_AT) break
        leftAt.delete(old)
      }
    }
    let starting = 0
    const startFocus = () => {
      // The page's address, which the address bar doesn't follow in TV mode (memory history): for tests and debugging.
      document.documentElement.dataset.tvPage = router.state.location.href
      window.clearInterval(starting)
      const was = leftAt.get(entry())
      let tries = 0
      starting = window.setInterval(() => {
        tries++
        const active = document.activeElement
        if (active && active !== document.body && active.isConnected) {
          window.clearInterval(starting)
          return
        }
        const back =
          was && was !== START
            ? document.querySelector<HTMLElement>(
                `main a[href="${CSS.escape(was)}"]`
              )
            : null
        // A moment for the page's data: where it was, or its marked start (Play, a grid's first row), before any first
        // thing on the page.
        const waiting = tries < (was && was !== START ? 8 : 4)
        const done = back
          ? (focusOn(back), true)
          : was && was !== START && waiting
            ? false
            : focusStart(waiting)
        if (!done) {
          if (tries > 30) window.clearInterval(starting)
          return
        }
        window.clearInterval(starting)
      }, 100)
    }
    startFocus()
    const unsubscribeLeave = router.subscribe("onBeforeNavigate", onLeave)
    const unsubscribe = router.subscribe("onResolved", startFocus)

    return () => {
      window.removeEventListener("keydown", onKeyCapture, true)
      window.removeEventListener("keydown", onKeyDown)
      window.removeEventListener("keyup", onKeyUp)
      window.removeEventListener("keydown", fill, true)
      window.removeEventListener("click", fill, true)
      window.removeEventListener("gamepaddisconnected", onPadGone)
      for (const tap of taps.values()) window.clearTimeout(tap.timer)
      holdEnded()
      cancelAnimationFrame(frame)
      document.removeEventListener("focusin", onFocusIn)
      window.clearInterval(starting)
      unsubscribe()
      unsubscribeLeave()
    }
  }, [router])

  // Edge on Xbox hands the controller to a page only in its game controls (not in an Xbox app, which sends keys); on
  // plain http an Xbox is only known by TV mode having been turned on by a controller.
  const hint = (isXbox() || turnedOnByPad()) && !inXboxApp() && !padSeen
  return hint ? (
    <div
      role="status"
      data-testid="tv-hint"
      className="pointer-events-none fixed inset-x-0 bottom-[max(3vh,env(safe-area-inset-bottom))] z-50 flex justify-center"
    >
      <span className="rounded-full bg-background/90 px-4 py-1.5 text-sm shadow-lg ring-1 ring-border backdrop-blur">
        Hold ≡ and choose Use game controls
      </span>
    </div>
  ) : null
}
