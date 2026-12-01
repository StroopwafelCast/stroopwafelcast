import { describe, expect, it } from "vitest"
import { mergeUnits, unitAt, type DiscUnit } from "./disc-subtitles"

function unit(start: number, end: number | null, forced = false): DiscUnit {
  return {
    stream: 0,
    start,
    end,
    forced,
    x: 0,
    y: 0,
    width: 1,
    height: 1,
    colours: [0, 1, 2, 3],
    contrasts: [0, 15, 15, 15],
    pixels: "AQA=",
  }
}

describe("disc subtitles", () => {
  const units = [unit(1, 3), unit(5, null, true), unit(9, 10), unit(30, null)]

  it("show the unit on screen, an open one until the next (at most 10 s)", () => {
    expect(unitAt(units, 0.5, false)).toBeNull()
    expect(unitAt(units, 2, false)?.start).toBe(1)
    expect(unitAt(units, 3.5, false)).toBeNull()
    expect(unitAt(units, 8.9, false)?.start).toBe(5)
    expect(unitAt(units, 9.5, false)?.start).toBe(9)
    expect(unitAt(units, 39, false)?.start).toBe(30)
    expect(unitAt(units, 41, false)).toBeNull()
  })

  it("show only forced units when the disc's subtitles are off", () => {
    expect(unitAt(units, 2, true)).toBeNull()
    expect(unitAt(units, 6, true)?.start).toBe(5)
    expect(unitAt(units, 9.5, true)).toBeNull() // the next unit took its place
  })

  it("merge pages in time order without duplicates", () => {
    const merged = mergeUnits(
      [unit(9, 10), unit(30, null)],
      [unit(1, 3), unit(9, 10)]
    )
    expect(merged.map((u) => u.start)).toEqual([1, 9, 30])
  })
})
