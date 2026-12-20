import { describe, expect, it } from "vitest"

import { markablePlayed, partlyWatched } from "./played-state"

describe("the played items in an item's menu", () => {
  it("offers Mark played for an unplayed item", () => {
    expect(markablePlayed({ played: false })).toBe(true)
    expect(markablePlayed({ played: false, positionTicks: 900 })).toBe(true)
  })

  it("offers Mark played again for a played film being watched again", () => {
    expect(
      markablePlayed({ played: true, positionTicks: 15_000_000_000 })
    ).toBe(true)
    expect(partlyWatched({ played: true, positionTicks: 15_000_000_000 })).toBe(
      false
    )
  })

  it("offers only Mark unplayed for a played item without a resume point", () => {
    expect(markablePlayed({ played: true, positionTicks: 0 })).toBe(false)
    expect(markablePlayed({ played: true })).toBe(false)
  })
})
