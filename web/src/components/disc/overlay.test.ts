import { describe, expect, it } from "vitest"
import { hit, initialButton, move } from "./buttons"
import {
  buttonsFor,
  decodePixels,
  forcedPress,
  paint,
  selectable,
  type Button,
  type Highlight,
  type Overlay,
} from "./overlay"
import { containRect, toStorage } from "./picture-rect"

const encode = (pairs: number[]) => btoa(String.fromCharCode(...pairs))

function button(
  number: number,
  x1: number,
  y1: number,
  x2: number,
  y2: number,
  rest: Partial<Button> = {}
): Button {
  return {
    number,
    colourTable: 1,
    x1,
    y1,
    x2,
    y2,
    autoAction: false,
    up: 0,
    down: 0,
    left: 0,
    right: 0,
    command: "",
    ...rest,
  }
}

describe("overlay pixels", () => {
  it("expands (value, run − 1) pairs", () => {
    expect([...decodePixels(encode([0, 2, 3, 0, 1, 1]), 6)]).toEqual([
      0, 0, 0, 3, 1, 1,
    ])
  })

  it("paints the overlay's own colours, and the colour table inside the highlighted button", () => {
    // The real disc's root menu: outside buttons nothing shows; Play's table 000047a0 puts palette 0 (red) at alpha
    // 10/15 on pattern pixels (value 1), 7/15 on value 2 and 4/15 on value 3.
    const overlay: Overlay = {
      stream: 0,
      start: 0,
      end: null,
      forced: false,
      x: 0,
      y: 0,
      width: 4,
      height: 2,
      colours: [0, 0, 0, 0],
      contrasts: [0, 0, 0, 0],
      pixels: encode([0, 0, 1, 0, 2, 0, 3, 0, 1, 3]),
    }
    const highlight: Highlight = {
      start: 0,
      end: null,
      selectEnd: null,
      forcedSelect: 0,
      forcedActivate: 0,
      colours: [{ select: 0x000047a0, action: 0x111047a0 }],
      groups: [{ displayType: 1, buttons: [button(1, 0, 0, 3, 0)] }],
    }
    const out = new Uint8ClampedArray(4 * 2 * 4)
    const palette = ["#b51625", "#f7f7f7"]
    const pixels = decodePixels(overlay.pixels, 8)
    paint(
      out,
      4,
      2,
      overlay,
      pixels,
      palette,
      highlight,
      buttonsFor(highlight, true),
      { number: 1, activated: false }
    )
    const px = (x: number, y: number) => [
      ...out.slice((y * 4 + x) * 4, (y * 4 + x) * 4 + 4),
    ]
    expect(px(0, 0)).toEqual([0, 0, 0, 0])
    expect(px(1, 0)).toEqual([181, 22, 37, 170])
    expect(px(2, 0)).toEqual([181, 22, 37, 119])
    expect(px(3, 0)).toEqual([181, 22, 37, 68])
    expect(px(0, 1)).toEqual([0, 0, 0, 0]) // outside the button: the overlay's own (invisible) colours
    // Pressed: the action colours (palette 1, white).
    paint(
      out,
      4,
      2,
      overlay,
      pixels,
      palette,
      highlight,
      buttonsFor(highlight, true),
      { number: 1, activated: true }
    )
    expect(px(1, 0)).toEqual([247, 247, 247, 170])
  })

  it("takes the 16:9 layout of the buttons on a 16:9 picture", () => {
    const highlight = {
      groups: [
        { displayType: 4, buttons: [button(1, 0, 0, 1, 1)] },
        { displayType: 1, buttons: [button(1, 5, 5, 9, 9)] },
      ],
    } as unknown as Highlight
    expect(buttonsFor(highlight, true)[0].x1).toBe(5)
    expect(buttonsFor(highlight, false)[0].x1).toBe(0)
  })
})

describe("buttons", () => {
  const buttons = [
    button(1, 0, 0, 10, 10, { right: 2, left: 3 }),
    button(2, 20, 0, 30, 10, { left: 1, right: 3 }),
    button(3, 40, 0, 50, 10, { left: 2, right: 1 }),
  ]

  it("moves to the neighbours the disc names", () => {
    expect(move(buttons, 1, "right")).toBe(2)
    expect(move(buttons, 1, "left")).toBe(3)
    expect(move(buttons, 2, "up")).toBe(2) // no neighbour up: stays
  })

  it("starts on the forced button, else the remembered one, else the first", () => {
    expect(initialButton(buttons, { forcedSelect: 3 } as Highlight, 2)).toBe(3)
    expect(initialButton(buttons, { forcedSelect: 0 } as Highlight, 2)).toBe(2)
    expect(initialButton(buttons, null, 9)).toBe(1)
  })

  it("finds the button under a point", () => {
    expect(hit(buttons, 25, 5)).toBe(2)
    expect(hit(buttons, 15, 5)).toBe(0)
  })
})

describe("the picture's rectangle", () => {
  it("letterboxes a 16:9 picture on a 4:3 box and maps points to storage pixels", () => {
    const rect = containRect(800, 600, 16 / 9)
    expect(rect).toEqual({ x: 0, y: 75, width: 800, height: 450 })
    expect(toStorage(rect, { width: 720, height: 576 }, 400, 300)).toEqual({
      x: 360,
      y: 288,
    })
    expect(toStorage(rect, { width: 720, height: 576 }, 400, 10)).toBeNull()
  })
})

describe("menu timers", () => {
  const timed = (selectEnd: number | null, forcedActivate = 2) =>
    ({
      start: 0,
      end: null,
      selectEnd,
      forcedSelect: 0,
      forcedActivate,
      colours: [],
      groups: [],
    }) as Highlight

  it("press the forced button once picking ends, not before", () => {
    expect(forcedPress(timed(30), 29.9, 60)).toBe(0)
    expect(forcedPress(timed(30), 30, 60)).toBe(2)
    expect(forcedPress(timed(30, 0), 31, 60)).toBe(0)
    expect(forcedPress(timed(null), 99, 60)).toBe(0)
  })

  it("stop picking at the select end, but not past the cell's picture (its still holds the clock)", () => {
    expect(selectable(timed(30), 10, 60)).toBe(true)
    expect(selectable(timed(30), 31, 60)).toBe(false)
    expect(selectable(timed(30), 31, 2)).toBe(true)
    expect(forcedPress(timed(30), 31, 2)).toBe(0)
    expect(selectable(null, 0, 2)).toBe(false)
  })
})
