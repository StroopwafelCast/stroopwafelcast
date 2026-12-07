import { describe, expect, it } from "vitest"
import { activeLine } from "./lyrics-lines"

const lines = [
  { startMs: 1000, text: "one" },
  { startMs: 2500, text: "two" },
  { startMs: 2500, text: "" },
  { startMs: 4000, text: "three" },
]

describe("active line", () => {
  it("is none before the first line", () => {
    expect(activeLine(lines, 0)).toBe(-1)
    expect(activeLine(lines, 999)).toBe(-1)
  })

  it("is the last line started", () => {
    expect(activeLine(lines, 1000)).toBe(0)
    expect(activeLine(lines, 2499)).toBe(0)
    expect(activeLine(lines, 3000)).toBe(2)
    expect(activeLine(lines, 60_000)).toBe(3)
  })

  it("is none without lines", () => {
    expect(activeLine([], 5000)).toBe(-1)
  })
})
