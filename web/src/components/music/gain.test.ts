import { describe, expect, it } from "vitest"
import { gainFactor, gainFor, type GainTrack } from "./gain"

const song = (
  albumId: string,
  trackGain: number | null,
  albumGain: number | null = null
): GainTrack => ({
  albumId,
  trackGain,
  trackPeak: 0.9,
  albumGain,
  albumPeak: 1,
})

describe("gain", () => {
  const album = [song("a", -8, -6), song("a", -4, -6), song("a", -6, -6)]

  it("takes the album's gain when an album plays in order", () => {
    expect(gainFor(album, 1, "auto", false)).toEqual({ db: -6, peak: 1 })
  })

  it("takes the song's when shuffled or on its own", () => {
    expect(gainFor(album, 1, "auto", true)).toEqual({ db: -4, peak: 0.9 })
    const mixed = [song("a", -8, -6), song("b", -3, -2), song("c", -5, -5)]
    expect(gainFor(mixed, 1, "auto", false)).toEqual({ db: -3, peak: 0.9 })
  })

  it("follows a chosen mode", () => {
    expect(gainFor(album, 0, "track", false)?.db).toBe(-8)
    expect(gainFor([song("a", -8, -6)], 0, "album", true)?.db).toBe(-6)
    expect(gainFor(album, 0, "off", false)).toBeNull()
  })

  it("falls back to the song's gain until the album is known", () => {
    expect(gainFor([song("a", -8), song("a", -4)], 0, "album", false)?.db).toBe(
      -8
    )
  })

  it("gives a song not measured yet the queue's average", () => {
    const queue = [song("a", -8), song("b", null), song("c", -4)]
    expect(gainFor(queue, 1, "auto", false)).toEqual({ db: -6, peak: null })
    expect(gainFor([song("a", null)], 0, "auto", false)).toBeNull()
  })

  it("turns down, and up only as far as the peak allows", () => {
    expect(gainFactor(null)).toBe(1)
    expect(gainFactor({ db: -6, peak: 1.2 })).toBeCloseTo(0.501, 3)
    expect(gainFactor({ db: 6, peak: 0.25 })).toBeCloseTo(1.995, 3)
    expect(gainFactor({ db: 6, peak: 0.8 })).toBeCloseTo(1.25, 3)
    expect(gainFactor({ db: 3, peak: 1.1 })).toBe(1)
    expect(gainFactor({ db: 40, peak: 0.001 })).toBeCloseTo(3.981, 3)
  })
})
