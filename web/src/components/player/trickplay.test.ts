import { describe, expect, it } from "vitest"
import {
  complete,
  sheetsMade,
  sheetUrl,
  tileAt,
  type Trickplay,
} from "./trickplay"

// 25 minutes at one thumbnail per 10 s: 150 thumbnails in two sheets (100 and 50), the first one made so far.
const info: Trickplay = {
  interval: 10,
  width: 320,
  height: 180,
  columns: 10,
  rows: 10,
  count: 100,
  total: 150,
  version: "5f5e100-8dd1",
  picture: null,
  finer: false,
}

describe("trickplay", () => {
  it("finds a moment's thumbnail in its sheet", () => {
    expect(tileAt("f", info, 0)).toEqual({
      url: "/api/files/f/trickplay/0.webp?v=5f5e100-8dd1",
      x: 0,
      y: 0,
      width: 320,
      height: 180,
      sheetWidth: 3200,
      sheetHeight: 1800,
    })
    // 125 s: thumbnail 12, the second row's third.
    expect(tileAt("f", info, 125)).toMatchObject({ x: 640, y: 180 })
    // The last of the first sheet: 999 s.
    expect(tileAt("f", info, 999)).toMatchObject({ x: 2880, y: 1620 })
  })

  it("has nothing for thumbnails not made yet", () => {
    expect(tileAt("f", info, 1000)).toBeNull()
    expect(tileAt("f", { ...info, count: 0 }, 5)).toBeNull()
  })

  it("knows the last sheet is only as tall as its rows", () => {
    const done = { ...info, count: 150 }
    expect(tileAt("f", done, 1495)).toEqual({
      url: "/api/files/f/trickplay/1.webp?v=5f5e100-8dd1",
      x: 2880,
      y: 720,
      width: 320,
      height: 180,
      sheetWidth: 3200,
      sheetHeight: 900,
    })
    // Past the end (a duration rounded up) stays on the last thumbnail.
    expect(tileAt("f", done, 1510)).toMatchObject({ x: 2880, y: 720 })
    expect(complete(done)).toBe(true)
    expect(complete(info)).toBe(false)
  })

  it("lists the sheets made", () => {
    expect(sheetsMade(info)).toBe(1)
    expect(sheetsMade({ ...info, count: 150 })).toBe(2)
    expect(sheetUrl("f", info, 1)).toBe(
      "/api/files/f/trickplay/1.webp?v=5f5e100-8dd1"
    )
  })

  it("names a disc's title in its sheets", () => {
    expect(tileAt("f", info, 0, "1:2")?.url).toBe(
      "/api/files/f/trickplay/0.webp?v=5f5e100-8dd1&title=1%3A2"
    )
  })
})
