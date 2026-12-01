import { describe, expect, it } from "vitest"
import { arrowDirection, gamepadKeyCommand, HOLD_MS } from "./commands"
import {
  GamepadRepeater,
  heldCommands,
  REPEAT_AFTER,
  REPEAT_EVERY,
} from "./gamepad"
import { nextInDirection, scrollStep, type Box } from "./spatial"
import { inXboxApp, isXbox, tvOn } from "./tv-mode"

const XBOX =
  "Mozilla/5.0 (Windows NT 10.0; Win64; x64; Xbox; Xbox Series X) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0"
const DESKTOP =
  "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36 Edg/140.0.0.0"

describe("TV mode", () => {
  it("is on by itself on an Xbox, and as this device chose", () => {
    expect(isXbox(XBOX)).toBe(true)
    expect(isXbox(`${DESKTOP} WebView2 Xbox`)).toBe(true)
    expect(isXbox(DESKTOP)).toBe(false)
    expect(tvOn("auto", XBOX)).toBe(true)
    expect(tvOn("auto", DESKTOP)).toBe(false)
    expect(tvOn("on", DESKTOP)).toBe(true)
    expect(tvOn("off", XBOX)).toBe(false)
  })

  it("knows the Xbox app by the token its WebView2 adds", () => {
    const app = `${DESKTOP} Xbox StroopwafelCastXbox/0.9.2`
    expect(inXboxApp(app)).toBe(true)
    expect(isXbox(app)).toBe(true)
    expect(tvOn("auto", app)).toBe(true)
    expect(inXboxApp(XBOX)).toBe(false)
    expect(inXboxApp(`${DESKTOP} WebView2 Xbox`)).toBe(false)
  })
})

describe("keys", () => {
  it("knows the controller as an Xbox app's WebView2 sends it", () => {
    expect(gamepadKeyCommand({ key: "GamepadA", keyCode: 195 })).toBe("select")
    expect(gamepadKeyCommand({ key: "Unidentified", keyCode: 195 })).toBe(
      "select"
    )
    expect(gamepadKeyCommand({ key: "GamepadB", keyCode: 196 })).toBe("back")
    expect(gamepadKeyCommand({ key: "", keyCode: 200 })).toBe("previous")
    expect(gamepadKeyCommand({ key: "", keyCode: 214 })).toBe("left")
    expect(gamepadKeyCommand({ key: "GamepadMenu", keyCode: 207 })).toBe("more")
    expect(gamepadKeyCommand({ key: "Unidentified", keyCode: 197 })).toBe(
      "more"
    ) // X, as Edge's game controls send it
    // Ordinary keys go to their handlers as they are.
    expect(gamepadKeyCommand({ key: "Enter", keyCode: 13 })).toBeNull()
    expect(gamepadKeyCommand({ key: "ArrowUp", keyCode: 38 })).toBeNull()
    expect(arrowDirection("ArrowLeft")).toBe("left")
    expect(arrowDirection("a")).toBeNull()
  })
})

const buttons = (...pressed: number[]) =>
  Array.from({ length: 17 }, (_, i) => ({ pressed: pressed.includes(i) }))

describe("controller", () => {
  it("reads the buttons and the left stick past its dead zone", () => {
    expect([...heldCommands(buttons(0, 13), [0, 0])]).toEqual([
      "select",
      "down",
    ])
    expect([...heldCommands(buttons(), [-0.9, 0.3])]).toEqual(["left"])
    expect([...heldCommands(buttons(9), [0, 0])]).toEqual(["more"]) // ≡
    expect([...heldCommands(buttons(10), [0, 0])]).toEqual(["options"]) // left stick click
    expect([...heldCommands(buttons(2), [0, 0])]).toEqual(["more"]) // X
    expect([...heldCommands(buttons(11), [0, 0])]).toEqual([]) // the right stick click isn't used
    expect([...heldCommands(buttons(8), [0.2, -0.2])]).toEqual([]) // View is Edge's
  })

  it("gives a press once, and repeats a held direction like a keyboard", () => {
    const pad = new GamepadRepeater()
    const held = (...commands: string[]) =>
      new Set(commands) as Parameters<GamepadRepeater["step"]>[0]
    expect(pad.step(held("select", "right"), 0)).toEqual(["select", "right"])
    expect(pad.step(held("select", "right"), 16)).toEqual([])
    expect(pad.step(held("select", "right"), REPEAT_AFTER)).toEqual(["right"]) // A doesn't repeat
    expect(pad.step(held("select", "right"), REPEAT_AFTER + 16)).toEqual([])
    expect(
      pad.step(held("select", "right"), REPEAT_AFTER + REPEAT_EVERY)
    ).toEqual(["right"])
    expect(pad.step(held(), 1000)).toEqual([]) // released: nothing
    expect(pad.step(held("select"), 1016)).toEqual(["select"]) // pressed again
  })

  it("tells a tap of Y from a hold", () => {
    const pad = new GamepadRepeater()
    const held = (...commands: string[]) =>
      new Set(commands) as Parameters<GamepadRepeater["step"]>[0]
    // A tap: search, on release.
    expect(pad.step(held("search"), 0)).toEqual([])
    expect(pad.holding).toBe(0)
    expect(pad.step(held("search"), 200)).toEqual([])
    expect(pad.step(held(), 216)).toEqual(["search"])
    expect(pad.holding).toBeNull()
    // A hold: once, at HOLD_MS, and nothing on release.
    expect(pad.step(held("search"), 1000)).toEqual([])
    expect(pad.step(held("search"), 1000 + HOLD_MS)).toEqual(["hold"])
    expect(pad.holding).toBeNull()
    expect(pad.step(held("search"), 2000)).toEqual([])
    expect(pad.step(held(), 2016)).toEqual([])
  })

  it("leaves a held ≡ to Edge (its own menu), a tap is the item's menu", () => {
    const pad = new GamepadRepeater()
    const held = (...commands: string[]) =>
      new Set(commands) as Parameters<GamepadRepeater["step"]>[0]
    expect(pad.step(held("more"), 0)).toEqual([])
    expect(pad.step(held(), 120)).toEqual(["more"])
    expect(pad.step(held("more"), 1000)).toEqual([])
    expect(pad.step(held("more"), 1000 + HOLD_MS)).toEqual([])
    expect(pad.holding).toBeNull() // no ring: only Y's hold does something
    expect(pad.step(held(), 2500)).toEqual([])
  })
})

const box = (left: number, top: number, width = 100, height = 150): Box => ({
  left,
  top,
  right: left + width,
  bottom: top + height,
})

describe("spatial navigation", () => {
  // Two rows of posters (the second one shorter), and a tab bar above them.
  const tabs = [box(0, 0, 80, 30), box(90, 0, 80, 30), box(180, 0, 80, 30)]
  const row1 = [0, 110, 220, 330].map((x) => box(x, 60))
  const row2 = [0, 110].map((x) => box(x, 240))
  const all = [...tabs, ...row1, ...row2].map((b, i) => ({ box: b, item: i }))
  const go = (from: number, direction: "up" | "down" | "left" | "right") =>
    nextInDirection(
      all[from].box,
      all.filter((c) => c.item !== from),
      direction
    )

  it("moves along a row and stops at its end", () => {
    expect(go(3, "right")).toBe(4)
    expect(go(6, "right")).toBeNull()
    expect(go(3, "left")).toBeNull() // the tabs are above, not left
  })

  it("goes to the one below, else the nearest in a shorter row", () => {
    expect(go(4, "down")).toBe(8)
    expect(go(6, "down")).toBe(8) // the last poster of row 1 has nothing straight below
    expect(go(8, "up")).toBe(4)
  })

  it("reaches the tabs from the first row", () => {
    expect(go(3, "up")).toBe(0)
    expect(go(1, "down")).toBe(4)
    expect(go(0, "right")).toBe(1)
  })
})

describe("scrolling long text", () => {
  it("scrolls 80 % of what shows, as much as is left, then lets the D-pad move on", () => {
    // 1000 px of text in a 200 px box.
    expect(scrollStep(0, 1000, 200, "down")).toBe(160)
    expect(scrollStep(700, 1000, 200, "down")).toBe(100)
    expect(scrollStep(800, 1000, 200, "down")).toBe(0)
    expect(scrollStep(100, 1000, 200, "up")).toBe(-100)
    expect(scrollStep(0, 1000, 200, "up")).toBe(0)
    expect(scrollStep(100, 1000, 200, "left")).toBe(0)
    // Text that fits doesn't scroll.
    expect(scrollStep(0, 200, 200, "down")).toBe(0)
  })
})
