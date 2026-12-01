import { describe, expect, it } from "vitest"
import {
  add,
  current,
  cycleRepeat,
  ended,
  move,
  next,
  playNext,
  previous,
  remove,
  start,
  toggleShuffle,
  upNext,
  type QueueState,
} from "./queue"

const songs = ["a", "b", "c", "d", "e"]
const ids = (q: QueueState<string>) => q.entries.map((e) => e.track)
/** A random source that always picks the first remaining place: shuffles reverse nothing predictable but stay deterministic. */
const seeded = () => {
  let s = 7
  return () => {
    s = (s * 9301 + 49297) % 233280
    return s / 233280
  }
}

describe("queue", () => {
  it("starts at the song chosen", () => {
    const q = start(songs, 2, "off")
    expect(current(q)).toBe("c")
    expect(upNext(q).map((e) => e.track)).toEqual(["d", "e"])
  })

  it("shuffles behind the chosen song and goes back to the order when shuffle is off", () => {
    const q = start(songs, 3, "off", true, seeded())
    expect(current(q)).toBe("d")
    expect(ids(q).slice().sort()).toEqual(songs)
    const off = toggleShuffle(next(q)!)
    expect(ids(off)).toEqual(songs)
    expect(current(off)).toBe(current(next(q)!))
  })

  it("shuffling mid-queue keeps the song that's playing first", () => {
    const q = toggleShuffle(start(songs, 2, "off"), seeded())
    expect(q.index).toBe(0)
    expect(current(q)).toBe("c")
    expect(q.original?.map((e) => e.track)).toEqual(songs)
  })

  it("plays on to the end, then stops on the last song; repeat all starts over", () => {
    let q = start(songs, 4, "off")
    const end = ended(q)
    expect(end.stop).toBe(true)
    expect(current(end.state)).toBe("e")
    q = cycleRepeat(q) // all
    expect(current(ended(q).state)).toBe("a")
    expect(next(start(songs, 4, "off"))).toBeNull()
  })

  it("repeat one plays the same song again, but next still skips", () => {
    const q = cycleRepeat(cycleRepeat(start(songs, 1, "off")))
    expect(q.repeat).toBe("one")
    expect(ended(q).again).toBe(true)
    expect(current(next(q)!)).toBe("c")
  })

  it("previous restarts a song more than 3 seconds in, else goes back", () => {
    const q = start(songs, 2, "off")
    expect(previous(q, 10).restart).toBe(true)
    expect(current(previous(q, 1).state)).toBe("b")
    expect(previous(start(songs, 0, "off"), 1).restart).toBe(true)
  })

  it("play next goes right after the song playing, also in the original order", () => {
    const q = playNext(toggleShuffle(start(songs, 1, "off"), seeded()), ["x"])
    expect(ids(q)[1]).toBe("x")
    const order = q.original!.map((e) => e.track)
    expect(order.indexOf("x")).toBe(order.indexOf("b") + 1)
    expect(ids(add(start(songs, 0, "off"), ["y"])).at(-1)).toBe("y")
  })

  it("the same song can be queued twice and removed once", () => {
    let q = add(start(["a", "b"], 0, "off"), ["b"])
    expect(ids(q)).toEqual(["a", "b", "b"])
    q = remove(q, q.entries[1].key)
    expect(ids(q)).toEqual(["a", "b"])
    expect(remove(q, q.entries[0].key)).toBe(q) // not the one playing
  })

  it("removing before the song playing keeps it playing", () => {
    const q = start(songs, 3, "off")
    const after = remove(q, q.entries[0].key)
    expect(current(after)).toBe("d")
  })

  it("moves a song after another, keeping what plays", () => {
    const q = start(songs, 1, "off")
    const moved = move(q, q.entries[4].key, q.entries[1].key)
    expect(ids(moved)).toEqual(["a", "b", "e", "c", "d"])
    expect(current(moved)).toBe("b")
    expect(ids(move(q, q.entries[3].key, null))).toEqual([
      "d",
      "a",
      "b",
      "c",
      "e",
    ])
  })

  it("an empty queue starts with what's added", () => {
    const q = add(start([], 0, "all"), ["a"])
    expect(current(q)).toBe("a")
    expect(q.repeat).toBe("all")
  })
})
