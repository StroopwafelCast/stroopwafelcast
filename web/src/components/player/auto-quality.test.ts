import { describe, expect, it } from "vitest"
import {
  Bandwidth,
  DroppedFrames,
  higherLevel,
  ladder,
  lowerLevel,
  needsSpeedTest,
  readRemembered,
  REMEMBER_FOR,
  REMEMBER_NETWORKS,
  rememberedText,
  speedText,
  startLevel,
  tooSlow,
  upHold,
  type Level,
} from "./auto-quality"
import type { PlaybackInfo } from "./plan"

const film = (
  width: number,
  height: number,
  bitrate: number,
  canTranscode = true
) => ({ video: { width, height, bitrate }, canTranscode }) as unknown as PlaybackInfo

const Mbps = 1_000_000

describe("ladder", () => {
  it("is Auto's own stream, then the sizes smaller than the film", () => {
    expect(ladder(film(3840, 2080, 14 * Mbps))).toEqual([
      { quality: "auto", bitrate: 14 * Mbps * 1.3 },
      { quality: "1440", bitrate: 16 * Mbps },
      { quality: "1080", bitrate: 10 * Mbps },
      { quality: "720", bitrate: 5 * Mbps },
      { quality: "480", bitrate: 2 * Mbps },
    ])
  })

  it("leaves out sizes that need as much as Auto's measured stream", () => {
    const levels = ladder(film(3840, 2080, 14 * Mbps), 6 * Mbps)
    expect(levels.map((l) => l.quality)).toEqual(["auto", "720", "480"])
  })

  it("leaves out sizes larger than the screen", () => {
    const levels = ladder(film(3840, 2080, 14 * Mbps), undefined, [1920, 1080])
    expect(levels.map((l) => l.quality)).toEqual(["auto", "1080", "720", "480"])
  })

  it("has nothing below a film that's already small", () => {
    expect(ladder(film(854, 480, Mbps)).map((l) => l.quality)).toEqual(["auto"])
  })

  it("has nothing below the original without ffmpeg on the server (every smaller size is a transcode)", () => {
    expect(
      ladder(film(3840, 2080, 14 * Mbps, false)).map((l) => l.quality)
    ).toEqual(["auto"])
  })
})

describe("lowerLevel", () => {
  const levels: Level[] = [
    { quality: "auto", bitrate: 18 * Mbps },
    { quality: "1080", bitrate: 10 * Mbps },
    { quality: "720", bitrate: 5 * Mbps },
    { quality: "480", bitrate: 2 * Mbps },
  ]

  it("picks the best size within 70 % of the measured speed", () => {
    expect(lowerLevel(levels, "auto", 9 * Mbps)?.quality).toBe("720")
    expect(lowerLevel(levels, "auto", 15 * Mbps)?.quality).toBe("1080")
  })

  it("always goes at least one step down", () => {
    // The estimate says 1080p fits, but 1080p is what stalled.
    expect(lowerLevel(levels, "1080", 30 * Mbps)?.quality).toBe("720")
  })

  it("goes one step down without a measurement, to the bottom when nothing fits", () => {
    expect(lowerLevel(levels, "auto", null)?.quality).toBe("1080")
    expect(lowerLevel(levels, "auto", 1 * Mbps)?.quality).toBe("480")
  })

  it("has nothing below the bottom", () => {
    expect(lowerLevel(levels, "480", 1 * Mbps)).toBeNull()
  })
})

describe("higherLevel", () => {
  const levels: Level[] = [
    { quality: "auto", bitrate: 18 * Mbps },
    { quality: "1080", bitrate: 10 * Mbps },
    { quality: "720", bitrate: 5 * Mbps },
    { quality: "480", bitrate: 2 * Mbps },
  ]

  it("climbs to the best level within 60 % of the measured speed", () => {
    expect(higherLevel(levels, "480", 20 * Mbps)?.quality).toBe("1080")
    expect(higherLevel(levels, "480", 40 * Mbps)?.quality).toBe("auto")
  })

  it("stays when nothing above fits, without a measurement, and at the top", () => {
    expect(higherLevel(levels, "720", 9 * Mbps)).toBeNull() // 1080p needs 16.7 Mbps
    expect(higherLevel(levels, "480", null)).toBeNull()
    expect(higherLevel(levels, "auto", 100 * Mbps)).toBeNull()
  })

  it("never climbs to a level the device dropped frames at, or above it", () => {
    expect(higherLevel(levels, "480", 40 * Mbps, "1080")?.quality).toBe("720")
    expect(higherLevel(levels, "720", 40 * Mbps, "1080")).toBeNull()
    expect(higherLevel(levels, "1080", 40 * Mbps, "auto")).toBeNull()
  })
})

describe("startLevel", () => {
  const levels: Level[] = [
    { quality: "auto", bitrate: 18 * Mbps },
    { quality: "1080", bitrate: 10 * Mbps },
    { quality: "720", bitrate: 5 * Mbps },
    { quality: "480", bitrate: 2 * Mbps },
  ]

  it("starts at the original when it fits the last speed, or none is known", () => {
    expect(startLevel(levels, 40 * Mbps)).toBeNull()
    expect(startLevel(levels, null)).toBeNull()
  })

  it("starts at the best size within 70 % of the last speed", () => {
    expect(startLevel(levels, 20 * Mbps)?.quality).toBe("1080")
    expect(startLevel(levels, 3 * Mbps)?.quality).toBe("480")
    expect(startLevel(levels, 1 * Mbps)?.quality).toBe("480") // the bottom: better than nothing
  })

  it("has nothing to choose for a film without smaller sizes", () => {
    expect(startLevel([levels[0]], 1 * Mbps)).toBeNull()
  })
})

describe("needsSpeedTest", () => {
  const levels: Level[] = [
    { quality: "auto", bitrate: 18 * Mbps },
    { quality: "1080", bitrate: 10 * Mbps },
    { quality: "480", bitrate: 2 * Mbps },
  ]

  it("tests when nothing is remembered for this network", () => {
    expect(needsSpeedTest(levels, null)).toBe(true)
  })

  it("trusts a remembered speed that says the original fits", () => {
    expect(needsSpeedTest(levels, 40 * Mbps)).toBe(false)
  })

  it("checks a remembered speed that says lower before starting lower", () => {
    expect(needsSpeedTest(levels, 3 * Mbps)).toBe(true)
  })

  it("never tests when there's nothing to choose", () => {
    expect(needsSpeedTest([levels[0]], null)).toBe(false)
  })
})

describe("readRemembered", () => {
  const now = Date.UTC(2026, 10, 12)
  const home = "192.168.1.0/24"
  const phone = "84.25.111.0/24"

  it("reads back what was stored for the network", () => {
    const text = rememberedText(null, home, 3.2 * Mbps, now - 1000)
    expect(readRemembered(text, home, now)).toBe(3_200_000)
  })

  it("knows nothing about another network", () => {
    const text = rememberedText(null, home, 50 * Mbps, now - 1000)
    expect(readRemembered(text, phone, now)).toBeNull()
  })

  it("keeps each network's own speed", () => {
    let text = rememberedText(null, home, 50 * Mbps, now - 2000)
    text = rememberedText(text, phone, 3 * Mbps, now - 1000)
    expect(readRemembered(text, home, now)).toBe(50 * Mbps)
    expect(readRemembered(text, phone, now)).toBe(3 * Mbps)
    text = rememberedText(text, home, 40 * Mbps, now)
    expect(readRemembered(text, home, now)).toBe(40 * Mbps)
  })

  it(`keeps the ${REMEMBER_NETWORKS} most recent networks`, () => {
    let text: string | null = null
    for (let i = 0; i <= REMEMBER_NETWORKS; i++)
      text = rememberedText(text, `10.0.${i}.0/24`, (i + 1) * Mbps, now - 10_000 + i)
    expect(readRemembered(text, "10.0.0.0/24", now)).toBeNull()
    expect(readRemembered(text, "10.0.1.0/24", now)).toBe(2 * Mbps)
    expect(Object.keys(JSON.parse(text!))).toHaveLength(REMEMBER_NETWORKS)
  })

  it("forgets a speed from over a week ago", () => {
    const old = rememberedText(null, home, 3 * Mbps, now - REMEMBER_FOR - 1)
    expect(readRemembered(old, home, now)).toBeNull()
  })

  it("ignores nothing, junk, nonsense and phase 3's one speed per device", () => {
    expect(readRemembered(null, home, now)).toBeNull()
    expect(readRemembered("", home, now)).toBeNull()
    expect(readRemembered("{", home, now)).toBeNull()
    expect(readRemembered("[1]", home, now)).toBeNull()
    expect(readRemembered(`{"${home}":{"bps":"fast","at":1}}`, home, now)).toBeNull()
    expect(readRemembered(rememberedText(null, home, 0, now), home, now)).toBeNull()
    expect(
      readRemembered(rememberedText(null, home, Mbps, now + 60_000), home, now)
    ).toBeNull()
    expect(readRemembered(`{"bps":3000000,"at":${now}}`, home, now)).toBeNull()
  })

  it("writes over junk", () => {
    const text = rememberedText("{", home, 3 * Mbps, now)
    expect(readRemembered(text, home, now)).toBe(3 * Mbps)
  })
})

describe("DroppedFrames", () => {
  /** Readings once a second at 24 fps, dropping `share` of the frames. */
  const play = (d: DroppedFrames, seconds: number, share: number, from = 0) => {
    let result = false
    for (let i = 0; i <= seconds; i++) {
      const total = (from + i) * 24
      result = d.add((from + i) * 1000, total, Math.round(total * share))
    }
    return result
  }

  it("says nothing before 10 s of readings", () => {
    expect(play(new DroppedFrames(), 9, 0.5)).toBe(false)
  })

  it("is over 15 % of the frames dropped for 10 s", () => {
    expect(play(new DroppedFrames(), 10, 0.3)).toBe(true)
    expect(play(new DroppedFrames(), 30, 0.1)).toBe(false)
  })

  it("judges only the last 10 s", () => {
    const d = new DroppedFrames()
    // 30 s smooth, then 10 s at 30 % dropped: the window holds only those.
    play(d, 30, 0)
    let result = false
    for (let i = 31; i <= 40; i++)
      result = d.add(i * 1000, i * 24, Math.round((i - 30) * 24 * 0.3))
    expect(result).toBe(true)
  })

  it("starts over after a reset or when the element's counters do", () => {
    const d = new DroppedFrames()
    play(d, 8, 0.5)
    d.reset()
    expect(play(d, 5, 0.5, 20)).toBe(false)
    // A new source counts from zero again: no negative frames, no verdict yet.
    expect(d.add(26_000, 24, 12)).toBe(false)
  })

  it("needs enough frames to say anything", () => {
    const d = new DroppedFrames()
    // A slideshow at 2 fps: 20 frames in 10 s.
    let result = false
    for (let i = 0; i <= 10; i++) result = d.add(i * 1000, i * 2, i)
    expect(result).toBe(false)
  })
})

it("waits longer to climb after each drop", () => {
  expect([1, 2, 3, 4].map(upHold)).toEqual([30_000, 60_000, 120_000, 240_000])
  expect(upHold(10)).toBe(600_000)
})

describe("tooSlow", () => {
  it("is a stall, whatever was measured", () => {
    expect(
      tooSlow({ stalled: true, ahead: 20, bandwidth: null, bitrate: null })
    ).toBe(true)
  })

  it("is little buffered with the film arriving at about real time", () => {
    const slow = { stalled: false, bandwidth: 9 * Mbps, bitrate: 8.5 * Mbps }
    expect(tooSlow({ ...slow, ahead: 5 })).toBe(true)
    expect(tooSlow({ ...slow, ahead: 20 })).toBe(false) // plenty buffered: not yet
    expect(tooSlow({ ...slow, ahead: 5, bandwidth: 40 * Mbps })).toBe(false)
  })

  it("needs a measurement to judge without a stall", () => {
    expect(
      tooSlow({ stalled: false, ahead: 1, bandwidth: null, bitrate: 8 * Mbps })
    ).toBe(false)
  })
})

describe("Bandwidth", () => {
  it("counts its measurements", () => {
    const b = new Bandwidth()
    b.sample(100_000, 0.1) // not a measurement yet: under 0.2 s and 512 KB
    expect(b.measurements).toBe(0)
    b.sample(100_000, 0.1)
    b.sample(600_000, 0.01)
    expect(b.measurements).toBe(2)
  })

  it("knows nothing before a sample", () => {
    expect(new Bandwidth().estimate).toBeNull()
  })

  it("is the speed it measured", () => {
    const b = new Bandwidth()
    for (let i = 0; i < 10; i++) b.sample(1_000_000, 1) // 1 MB/s = 8 Mbps
    expect(b.estimate).toBeCloseTo(8 * Mbps, -3)
  })

  it("drops at once and rises slowly", () => {
    const b = new Bandwidth()
    for (let i = 0; i < 20; i++) b.sample(2_500_000, 1) // 20 Mbps
    for (let i = 0; i < 3; i++) b.sample(250_000, 1) // 2 Mbps for 3 s
    const dropped = b.estimate!
    expect(dropped).toBeLessThan(11 * Mbps) // the fast average already sank halfway
    for (let i = 0; i < 2; i++) b.sample(2_500_000, 1) // back to 20 Mbps
    expect(b.estimate!).toBeLessThan(15 * Mbps) // the slow average holds it down
  })

  it("measures small chunks milliseconds apart as the speed they add up to", () => {
    // A connection throttled to 3 Mbps hands over 1.5 kB every 4 ms.
    const b = new Bandwidth()
    for (let i = 0; i < 1000; i++) b.sample(1_500, 0.004)
    expect(b.estimate!).toBeCloseTo(3 * Mbps, -4)
  })

  it("measures a fast connection without waiting for 0.2 s of it", () => {
    // 1 MB parts in 16 ms each (500 Mbps): the first part is a measurement on its own.
    const b = new Bandwidth()
    b.sample(1_000_000, 0.016)
    expect(b.estimate!).toBeCloseTo(500 * Mbps, -6)
  })

  it("lets a burst lift the estimate, not take it over", () => {
    const b = new Bandwidth()
    b.sample(10_000_000, 10) // 8 Mbps for 10 s
    // What arrived while the page was busy, handed over at once: 600 kB in 10 ms.
    b.sample(600_000, 0.01)
    expect(b.estimate!).toBeGreaterThan(8 * Mbps)
    expect(b.estimate!).toBeLessThan(16 * Mbps)
  })

  it("sees a connection that's fast again within a few parts", () => {
    const b = new Bandwidth()
    for (let i = 0; i < 60; i++) b.sample(375_000, 1) // a minute at 3 Mbps
    // Then 1 MB parts from the server's memory over a fast link, in 5 ms each.
    for (let i = 0; i < 4; i++) b.sample(1_000_000, 0.005)
    // Enough to climb back to a 10 Mbps original (60 % of the speed: 17 Mbps).
    expect(b.estimate!).toBeGreaterThan(17 * Mbps)
  })

  it("trusts an ordinary speed that holds for a few parts, not a burst", () => {
    const b = new Bandwidth()
    for (let i = 0; i < 60; i++) b.sample(375_000, 1) // a minute at 3 Mbps
    // Then 1 MB parts at 40 Mbps, two measurements each.
    for (let i = 0; i < 5; i++) b.sample(524_288, 0.105)
    expect(b.steady).toBe(b.estimate)
    expect(b.steady!).toBeLessThan(7 * Mbps)
    b.sample(524_288, 0.105)
    expect(b.estimate!).toBeLessThan(7 * Mbps)
    expect(b.steady!).toBeCloseTo(40 * Mbps, -6)
    // One slow measurement, and the averages decide again.
    b.sample(375_000, 1)
    expect(b.steady!).toBe(b.estimate)
  })
})

it("speedText", () => {
  expect(speedText(2_900_000)).toBe("2.9 Mbps")
  expect(speedText(14_000_000)).toBe("14 Mbps")
  expect(speedText(750_000)).toBe("750 kbps")
})
