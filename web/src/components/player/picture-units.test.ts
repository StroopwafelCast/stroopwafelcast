import { describe, expect, it } from "vitest"
import { frameRect } from "@/components/disc/picture-rect"
import { keptInside, placeUnit } from "./picture-units"

describe("picture subtitle placement", () => {
  const line = { x: 760, y: 950, width: 400, height: 60 }
  const hd = { width: 1920, height: 1080 }

  it("puts a unit where it was authored on a film of the frame's size", () => {
    const at = placeUnit(
      line,
      hd,
      hd,
      { x: 0, y: 0, width: 960, height: 540 },
      { width: 960, height: 540 }
    )
    expect(at).toEqual({ x: 380, y: 475, width: 200, height: 30 })
  })

  it("keeps a smaller encode's lines in the same place", () => {
    const at = placeUnit(
      line,
      hd,
      { width: 1280, height: 720 },
      { x: 0, y: 0, width: 960, height: 540 },
      { width: 960, height: 540 }
    )
    expect(at).toEqual({ x: 380, y: 475, width: 200, height: 30 })
  })

  it("puts a cropped film's lines below its picture, as on the frame", () => {
    // A 1920 × 800 film in a 1920 × 1080 box: the picture from y 140 to 940, the frame around it.
    const picture = { x: 0, y: 140, width: 1920, height: 800 }
    const at = placeUnit(line, hd, { width: 1920, height: 800 }, picture, hd)
    expect(at.y).toBe(950)
    expect(at.x).toBe(760)
  })

  it("keeps a line inside the box when the frame reaches past it", () => {
    // The same film on a wide phone: the picture fills the height, the frame's bottom is off screen.
    const picture = { x: 0, y: 0, width: 2400, height: 1000 }
    const at = placeUnit(line, hd, { width: 1920, height: 800 }, picture, {
      width: 2400,
      height: 1000,
    })
    expect(at.y).toBe(970 - at.height)
  })

  it("stretches a DVD's frame onto its wide picture", () => {
    const sd = { width: 720, height: 576 }
    const at = placeUnit(
      { x: 360, y: 500, width: 360, height: 40 },
      sd,
      sd,
      { x: 0, y: 0, width: 1024, height: 576 },
      { width: 1024, height: 576 }
    )
    expect(at).toEqual({ x: 512, y: 500, width: 512, height: 40 })
  })

  it("centres a 4:3 film in a wide frame", () => {
    const picture = { x: 240, y: 0, width: 1440, height: 1080 }
    const at = placeUnit(line, hd, { width: 1440, height: 1080 }, picture, hd)
    expect(at.x).toBe(760)
  })
})

describe("black bars out of view", () => {
  const wide = { x: 0, y: 0.125, width: 1, height: 0.75 } // 16:9 frame, 2.37:1 picture

  it("fills a window wider than the frame with the picture", () => {
    const at = frameRect(2400, 1000, 16 / 9, wide)
    expect(at.width).toBeCloseTo(2370.4, 0)
    expect(at.y + 0.125 * at.height).toBeCloseTo(0)
    expect(0.75 * at.height).toBeCloseTo(1000)
  })

  it("changes nothing on a 16:9 window, or without bars", () => {
    const at = frameRect(1600, 900, 16 / 9, wide)
    expect([at.x, at.y, at.width, at.height].map(Math.round)).toEqual([
      0, 0, 1600, 900,
    ])
    expect(frameRect(2400, 900, 16 / 9, null)).toEqual({
      x: 400,
      y: 0,
      width: 1600,
      height: 900,
    })
  })

  it("keeps a line from the bar on screen", () => {
    const hd = { width: 1920, height: 1080 }
    const box = { width: 2400, height: 1000 }
    const at = placeUnit(
      { x: 760, y: 980, width: 400, height: 60 },
      hd,
      hd,
      frameRect(box.width, box.height, 16 / 9, wide),
      box
    )
    expect(at.y + at.height).toBeCloseTo(970)
  })

  it("keeps the bottom of a line taller than the screen", () => {
    expect(keptInside(-100, 1200, 1000)).toBe(-230)
    expect(keptInside(950, 100, 1000)).toBe(870)
    expect(keptInside(-20, 100, 1000)).toBe(0)
  })
})
