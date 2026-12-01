import { describe, expect, it } from "vitest"
import {
  BUDGET,
  FIRST_BYTES,
  LONG_ENOUGH,
  MAX_BYTES,
  measureSpeed,
  nextSize,
  testDone,
} from "./speed-test"

const Mbps = 1_000_000
const KB = 1024
const MB = 1024 * 1024

/**
 * A connection of `bps` with a clock that moves as the bytes arrive: each request waits `latency` ms for its first
 * byte, then hands the body over in `chunk`-sized pieces at the link's speed.
 */
function link({
  bps,
  chunk = 64 * KB,
  latency = 20,
  answer,
}: {
  bps: number
  chunk?: number
  latency?: number
  answer?: (bytes: number) => Response | Promise<Response>
}) {
  let clock = 0
  const sizes: number[] = []
  const fetch = async (url: string, init: RequestInit) => {
    const bytes = Number(new URL(url, "http://server").searchParams.get("bytes"))
    sizes.push(bytes)
    if (answer) return answer(bytes)
    clock += latency
    let sent = 0
    const body = new ReadableStream<Uint8Array>({
      pull(controller) {
        if (init.signal?.aborted) {
          controller.error(new DOMException("Aborted", "AbortError"))
          return
        }
        if (sent >= bytes) {
          controller.close()
          return
        }
        const n = Math.min(chunk, bytes - sent)
        clock += ((n * 8) / bps) * 1000
        sent += n
        controller.enqueue(new Uint8Array(n))
      },
      // Pulled only when read, so the clock is where the reader is (a queue would run it a chunk ahead).
    }, { highWaterMark: 0 })
    return new Response(body, { status: 200 })
  }
  return { fetch, now: () => clock, sizes, elapsed: () => clock }
}

describe("nextSize", () => {
  it("aims at 0.4 s at the speed measured so far", () => {
    expect(nextSize(512 * KB, 40 * Mbps)).toBe(2_000_000) // 40 Mbps × 0.4 s = 2 MB
  })

  it("grows at least ×2 and at most ×8, and never past the largest", () => {
    expect(nextSize(512 * KB, 1 * Mbps)).toBe(1 * MB)
    expect(nextSize(512 * KB, 1000 * Mbps)).toBe(4 * MB)
    expect(nextSize(4 * MB, 1000 * Mbps)).toBe(MAX_BYTES)
  })
})

describe("testDone", () => {
  it("is done once the speed covers what the film needs", () => {
    expect(testDone({ bytes: FIRST_BYTES, bps: 20 * Mbps, seconds: 0.05, need: 15 * Mbps })).toBe(true)
    expect(testDone({ bytes: FIRST_BYTES, bps: 10 * Mbps, seconds: 0.05, need: 15 * Mbps })).toBe(false)
  })

  it("is done after a download long enough to trust, or the largest", () => {
    expect(testDone({ bytes: FIRST_BYTES, bps: 10 * Mbps, seconds: LONG_ENOUGH, need: Infinity })).toBe(true)
    expect(testDone({ bytes: MAX_BYTES, bps: 1000 * Mbps, seconds: 0.13, need: Infinity })).toBe(true)
  })
})

describe("measureSpeed", () => {
  it("is done after one small download when the connection covers what the film needs", async () => {
    const net = link({ bps: 100 * Mbps })
    const speed = await measureSpeed({ need: 15 * Mbps, ...net })
    expect(speed).toBeCloseTo(100 * Mbps, -5)
    expect(net.sizes).toEqual([FIRST_BYTES])
  })

  it("measures a slow connection with its first download", async () => {
    const net = link({ bps: 3 * Mbps })
    const speed = await measureSpeed({ need: 15 * Mbps, ...net })
    expect(speed).toBeCloseTo(3 * Mbps, -4)
    expect(net.sizes).toEqual([FIRST_BYTES]) // 1.4 s: long enough
    expect(net.elapsed()).toBeLessThan(BUDGET)
  })

  it("grows the downloads until one takes long enough when nothing says what's enough", async () => {
    const net = link({ bps: 100 * Mbps })
    const speed = await measureSpeed({ need: Infinity, ...net })
    expect(speed).toBeCloseTo(100 * Mbps, -5)
    expect(net.sizes).toEqual([FIRST_BYTES, 4 * MB]) // 4 MB at 100 Mbps: 0.34 s
  })

  it("stops at the largest download on a very fast connection", async () => {
    const net = link({ bps: 1000 * Mbps })
    const speed = await measureSpeed({ need: Infinity, ...net })
    expect(speed).toBeCloseTo(1000 * Mbps, -6)
    expect(net.sizes).toEqual([FIRST_BYTES, 4 * MB, MAX_BYTES])
  })

  it("takes a download that came in one piece as a reason to download more, not as a speed", async () => {
    const net = link({ bps: 200 * Mbps, chunk: 4 * MB })
    const speed = await measureSpeed({ need: 15 * Mbps, ...net })
    expect(net.sizes).toEqual([FIRST_BYTES, 4 * MB, MAX_BYTES])
    expect(speed).toBeCloseTo(200 * Mbps, -6)
  })

  it("ends with the speed so far when the budget runs out on a slow connection", async () => {
    const net = link({ bps: 1 * Mbps })
    const speed = await measureSpeed({ need: 15 * Mbps, ...net })
    expect(speed).toBeCloseTo(1 * Mbps, -4)
    expect(net.sizes).toEqual([FIRST_BYTES])
    expect(net.elapsed()).toBeLessThan(BUDGET + 600) // one chunk past the budget at most
  })

  it("says nothing when nothing could be timed within the budget", async () => {
    const net = link({ bps: 50 * Mbps, latency: BUDGET + 500 })
    expect(await measureSpeed({ need: 15 * Mbps, ...net })).toBeNull()
  })

  it("says nothing when the server has no speed test or the network fails", async () => {
    const missing = link({ bps: 50 * Mbps, answer: () => new Response(null, { status: 404 }) })
    expect(await measureSpeed({ need: 15 * Mbps, ...missing })).toBeNull()
    const broken = link({
      bps: 50 * Mbps,
      answer: () => Promise.reject(new TypeError("Failed to fetch")),
    })
    expect(await measureSpeed({ need: 15 * Mbps, ...broken })).toBeNull()
  })

  it("stops when the player goes away", async () => {
    const leaving = new AbortController()
    leaving.abort()
    const net = link({ bps: 50 * Mbps })
    expect(await measureSpeed({ need: 15 * Mbps, signal: leaving.signal, ...net })).toBeNull()
    expect(net.sizes).toEqual([])

    const later = new AbortController()
    const midway = link({
      bps: 50 * Mbps,
      answer: () => {
        later.abort()
        return Promise.reject(new DOMException("Aborted", "AbortError"))
      },
    })
    expect(await measureSpeed({ need: 15 * Mbps, signal: later.signal, ...midway })).toBeNull()
  })
})
