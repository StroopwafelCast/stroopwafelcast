/**
 * What a controller or remote asks for, whichever way it arrives: the Gamepad API (Edge on Xbox with "Use game
 * controls"), or keys (a keyboard, a TV remote, an Xbox app's WebView2, which sends the controller as `Gamepad*` keys).
 */
export type Command =
  | "up"
  | "down"
  | "left"
  | "right"
  | "select"
  | "back"
  | "more"
  | "search"
  | "hold"
  | "options"
  | "pageUp"
  | "pageDown"
  | "previous"
  | "next"

export type Direction = "up" | "down" | "left" | "right"

export const isDirection = (command: Command): command is Direction =>
  command === "up" ||
  command === "down" ||
  command === "left" ||
  command === "right"

/**
 * How long Y is held for its hold (`hold`: the player's Skip intro); let go sooner, it's a tap (`search`).
 */
export const HOLD_MS = 500

/**
 * The controller's keys as an Xbox app's WebView2 sends them (Windows' VirtualKey names and codes: GamepadA = 195 …
 * GamepadRightThumbstickLeft = 218; Edge's game controls send them too). Y and ≡ are told tap from hold by the input
 * layer. X and ≡ (Menu) are the item's menu, a left stick click the page's toolbar; the right stick click and View (in
 * Edge it can take the page's focus) aren't used.
 */
const GAMEPAD_KEYS: Record<string, Command> = {
  GamepadA: "select",
  GamepadB: "back",
  GamepadX: "more",
  GamepadY: "search",
  GamepadMenu: "more",
  GamepadLeftShoulder: "previous",
  GamepadRightShoulder: "next",
  GamepadLeftTrigger: "pageUp",
  GamepadRightTrigger: "pageDown",
  GamepadLeftThumbstickButton: "options",
  GamepadDPadUp: "up",
  GamepadDPadDown: "down",
  GamepadDPadLeft: "left",
  GamepadDPadRight: "right",
  GamepadLeftThumbstickUp: "up",
  GamepadLeftThumbstickDown: "down",
  GamepadLeftThumbstickLeft: "left",
  GamepadLeftThumbstickRight: "right",
}

const GAMEPAD_CODES: Record<number, Command> = {
  195: "select",
  196: "back",
  197: "more",
  198: "search",
  199: "next",
  200: "previous",
  201: "pageUp",
  202: "pageDown",
  203: "up",
  204: "down",
  205: "left",
  206: "right",
  207: "more",
  209: "options",
  211: "up",
  212: "down",
  213: "right",
  214: "left",
}

/**
 * A controller key that only an Xbox app's WebView2 sends (no handler knows it): the command, else null. Ordinary
 * keys (arrows, Enter, Escape) reach their handlers as they are.
 */
export function gamepadKeyCommand(e: {
  key: string
  keyCode: number
}): Command | null {
  return GAMEPAD_KEYS[e.key] ?? GAMEPAD_CODES[e.keyCode] ?? null
}

/** An ordinary key that means a direction (the arrows), for spatial navigation. */
export function arrowDirection(key: string): Direction | null {
  switch (key) {
    case "ArrowUp":
      return "up"
    case "ArrowDown":
      return "down"
    case "ArrowLeft":
      return "left"
    case "ArrowRight":
      return "right"
    default:
      return null
  }
}

/** The commands that are first an ordinary key on the focused element (the rest are the layer's own). */
export type KeyCommand = Exclude<
  Command,
  "search" | "hold" | "options" | "pageUp" | "pageDown"
>

/** The ordinary key each command becomes, so the handlers already there (players, menus, the DVD menu) see it. */
export const KEY_OF: Record<KeyCommand, { key: string; code: string }> = {
  up: { key: "ArrowUp", code: "ArrowUp" },
  down: { key: "ArrowDown", code: "ArrowDown" },
  left: { key: "ArrowLeft", code: "ArrowLeft" },
  right: { key: "ArrowRight", code: "ArrowRight" },
  select: { key: "Enter", code: "Enter" },
  back: { key: "Escape", code: "Escape" },
  // The context-menu key: the DVD menu takes it for its main menu; elsewhere it opens the focused item's menu.
  more: { key: "ContextMenu", code: "ContextMenu" },
  previous: { key: "PageUp", code: "PageUp" },
  next: { key: "PageDown", code: "PageDown" },
}

/** A tap of Y: opens the search dialog. */
export const SEARCH_EVENT = "stroopwafelcast:search"

/** Y held (`HOLD_MS`): whoever has a use for it takes it (the player skips the intro). */
export const HOLD_EVENT = "stroopwafelcast:hold"
