import { HOLD_MS, isDirection, type Command } from "./commands"

/**
 * The standard mapping's buttons (W3C Gamepad: what Chromium reports for an Xbox controller). X (2) and ≡ (Menu, 9)
 * are the item's menu (a tap: a held ≡ is Edge's own menu); a left stick click (10) the page's toolbar; Y (3) a tap or
 * a hold (`GamepadRepeater`). The right stick click and View (8, which can take the page's focus in Edge) aren't used.
 */
const BUTTONS: Partial<Record<number, Command>> = {
  0: "select", // A
  1: "back", // B
  2: "more", // X
  3: "search", // Y
  4: "previous", // LB
  5: "next", // RB
  6: "pageUp", // LT
  7: "pageDown", // RT
  9: "more", // ≡
  10: "options", // left stick click
  12: "up",
  13: "down",
  14: "left",
  15: "right",
}

/** The left stick counts as the D-pad past this. */
export const STICK_DEAD_ZONE = 0.6

/** A held direction or shoulder repeats after this long, then this often. */
export const REPEAT_AFTER = 300
export const REPEAT_EVERY = 80

/** What's held on a controller now: its buttons and the left stick as directions. */
export function heldCommands(
  buttons: readonly { pressed: boolean }[],
  axes: readonly number[]
): Set<Command> {
  const held = new Set<Command>()
  buttons.forEach((button, index) => {
    const command = BUTTONS[index]
    if (command && button.pressed) held.add(command)
  })
  const [x = 0, y = 0] = axes
  if (x <= -STICK_DEAD_ZONE) held.add("left")
  if (x >= STICK_DEAD_ZONE) held.add("right")
  if (y <= -STICK_DEAD_ZONE) held.add("up")
  if (y >= STICK_DEAD_ZONE) held.add("down")
  return held
}

/**
 * Buttons told tap from hold: let go within `HOLD_MS` a tap (the command, on release); held that long, their hold (Y:
 * `hold`, once; ≡: nothing, since holding it is how Edge's own menu comes up, to leave the game controls).
 */
export const HOLDS: Partial<Record<Command, Command | null>> = {
  search: "hold",
  more: null,
}
const tapped = (command: Command) => command in HOLDS

const repeats = (command: Command) =>
  isDirection(command) ||
  command === "previous" ||
  command === "next" ||
  command === "pageUp" ||
  command === "pageDown"

/**
 * Turns what's held, read again and again (every animation frame), into commands: one when a button goes down, and
 * for directions, shoulders and triggers held, repeats like a keyboard's. Y and ≡ are told tap from hold (`HOLDS`).
 */
export class GamepadRepeater {
  private held = new Map<
    Command,
    { since: number; last: number; fired: boolean }
  >()

  /** When Y went down, while it's held and its hold hasn't come yet (for what shows it filling up). */
  get holding(): number | null {
    const y = this.held.get("search")
    return y && !y.fired ? y.since : null
  }

  step(now: Set<Command>, at: number): Command[] {
    const out: Command[] = []
    for (const [command, seen] of this.held) {
      if (now.has(command)) continue
      if (tapped(command) && !seen.fired) out.push(command)
      this.held.delete(command)
    }
    for (const command of now) {
      const seen = this.held.get(command)
      if (!seen) {
        this.held.set(command, { since: at, last: at, fired: false })
        if (!tapped(command)) out.push(command)
      } else if (tapped(command)) {
        if (!seen.fired && at - seen.since >= HOLD_MS) {
          seen.fired = true
          const hold = HOLDS[command]
          if (hold) out.push(hold)
        }
      } else if (
        repeats(command) &&
        at - seen.since >= REPEAT_AFTER &&
        at - seen.last >= REPEAT_EVERY
      ) {
        seen.last = at
        out.push(command)
      }
    }
    return out
  }

  reset() {
    this.held.clear()
  }
}
