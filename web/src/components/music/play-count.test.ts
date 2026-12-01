import { describe, expect, it } from "vitest"
import { counts, listenedMore } from "./play-count"

describe("play count", () => {
  it("counts after half a song", () => {
    expect(counts(89, 180)).toBe(false)
    expect(counts(90, 180)).toBe(true)
  })

  it("counts after 4 minutes of a long song", () => {
    expect(counts(239, 1200)).toBe(false)
    expect(counts(240, 1200)).toBe(true)
  })

  it("counts listening, not seeking", () => {
    let listened = 0
    listened = listenedMore(listened, 0, 0.25)
    listened = listenedMore(listened, 0.25, 0.5)
    listened = listenedMore(listened, 0.5, 120) // a seek
    listened = listenedMore(listened, 120, 119) // back
    expect(listened).toBeCloseTo(0.5)
  })
})
