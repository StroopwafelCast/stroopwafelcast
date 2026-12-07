import { describe, expect, it } from "vitest"
import { firstSentence } from "./format"

describe("firstSentence", () => {
  it("cuts at the end of the first sentence", () => {
    expect(
      firstSentence(
        "No channels found. Check that the antenna is connected and powered: the stick doesn't power active antennas."
      )
    ).toBe("No channels found.")
  })

  it("cuts before the first colon", () => {
    expect(
      firstSentence(
        "TMDB rejected the API key: set another in Administration → Metadata fetching"
      )
    ).toBe("TMDB rejected the API key")
  })

  it("keeps a message without a break, and dots inside words", () => {
    expect(firstSentence("Couldn't reach tv.example.com")).toBe(
      "Couldn't reach tv.example.com"
    )
    expect(firstSentence("HTTP 404")).toBe("HTTP 404")
  })
})
