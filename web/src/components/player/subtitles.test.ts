import { describe, expect, it } from "vitest"
import { activeCues, addCues, cueParts } from "./subtitles"

describe("cue text", () => {
  it("keeps the speakers' colours and drops other tags", () => {
    expect(
      cueParts("<c.yellow>Is dit de weg?</c> <c.bg_blue.cyan>Ja &amp; nee</c>")
    ).toMatchObject([
      { text: "Is dit de weg?", colour: "yellow" },
      { text: " " },
      { text: "Ja & nee", colour: "cyan" },
    ])
    const plain = cueParts("<c.loud><v Ann>Hallo</v></c>")
    expect(plain).toMatchObject([{ text: "Hallo" }])
    expect(plain[0].colour).toBeUndefined()
  })
})

describe("live cues", () => {
  it("joins the parts of a cue, in any order", () => {
    const parts = [
      { start: 3, end: 4, text: "Hallo" },
      { start: 4.001, end: 6, text: "Hallo" },
      { start: 6, end: 6.5, text: "Hallo" },
    ]
    const whole = [{ start: 3, end: 6.5, text: "Hallo" }]
    expect(addCues([], parts)).toEqual(whole)
    expect(addCues(addCues([], [parts[0], parts[2]]), [parts[1]])).toEqual(
      whole
    )
    expect(addCues(whole, [parts[1]])).toEqual(whole) // loaded again
  })

  it("keeps other texts and later repeats apart", () => {
    const cues = addCues(
      [{ start: 1, end: 2, text: "Ja" }],
      [
        { start: 5, end: 6, text: "Ja" },
        { start: 2, end: 3, text: "Nee" },
      ]
    )
    expect(cues.map((c) => [c.start, c.text])).toEqual([
      [1, "Ja"],
      [2, "Nee"],
      [5, "Ja"],
    ])
    expect(activeCues(cues, 2)).toEqual([{ start: 2, end: 3, text: "Nee" }])
  })
})
