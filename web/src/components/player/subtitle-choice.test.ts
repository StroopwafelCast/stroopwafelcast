import { describe, expect, it } from "vitest"
import type { components } from "@/api/schema"
import { choiceOf, startSubtitle, trackFor } from "./subtitle-choice"

type Track = components["schemas"]["PlaybackSubtitle"]

const track = (key: string, over: Partial<Track> = {}): Track => ({
  key,
  text: true,
  external: true,
  language: "eng",
  label: "English",
  forced: false,
  isDefault: false,
  burnable: false,
  discStream: null,
  pictures: false,
  ...over,
})

describe("subtitle choice", () => {
  it("finds a track without a language in the next episode", () => {
    // A cartoon on the NAS: "<episode>.srt", no language in the name.
    const picked = track("x1", { language: null, label: "Subtitles" })
    const next = [track("x2", { language: null, label: "Subtitles" })]
    expect(trackFor(next, choiceOf(picked))?.key).toBe("x2")
    expect(startSubtitle(next, choiceOf(picked), "off", "eng")?.key).toBe("x2")
  })

  it("prefers the same label, then the same language, text before pictures", () => {
    const next = [
      track("pgs", { text: false, burnable: true, label: "English (SDH)" }),
      track("en"),
      track("sdh", { label: "English (SDH)" }),
      track("nl", { language: "nld", label: "Dutch" }),
    ]
    expect(
      trackFor(next, choiceOf(track("a", { label: "English (SDH)" })))?.key
    ).toBe("sdh")
    expect(
      trackFor(next, choiceOf(track("a", { label: "English 2" })))?.key
    ).toBe("en")
    expect(
      trackFor(next, choiceOf(track("a", { language: "fra", label: "French" })))
    ).toBeUndefined()
    const pictures = [track("pgs", { text: false, burnable: true })]
    expect(trackFor(pictures, choiceOf(track("a")))?.key).toBe("pgs")
  })

  it("never picks a disc's own, forced pictures or a picture that can't be drawn in", () => {
    const choice = choiceOf(
      track("a", { forced: true, label: "English (Forced)" })
    )
    expect(
      trackFor(
        [
          track("dvd:0", {
            text: false,
            burnable: true,
            discStream: 0,
            forced: true,
          }),
          track("pgs", { text: false, burnable: true, forced: true }),
        ],
        choice
      )
    ).toBeUndefined()
    const vobsub = track("vob", { text: false, burnable: false })
    expect(trackFor([vobsub], choiceOf(track("a")))).toBeUndefined()
  })

  it("keeps off for the show, but forced lines in the audio's language still show", () => {
    const tracks = [
      track("en"),
      track("forced", { forced: true, label: "English (Forced)" }),
    ]
    expect(
      startSubtitle(tracks, choiceOf(undefined), "eng", "nld")
    ).toBeUndefined()
    expect(startSubtitle(tracks, choiceOf(undefined), "eng", "eng")?.key).toBe(
      "forced"
    )
  })

  it("uses this device's language when the show has no choice or lacks its track", () => {
    const tracks = [
      track("nl", { language: "nld", label: "Dutch" }),
      track("en"),
    ]
    expect(startSubtitle(tracks, null, "eng", "nld")?.key).toBe("en")
    expect(startSubtitle(tracks, null, "off", "nld")).toBeUndefined()
    const french = choiceOf(track("a", { language: "fra", label: "French" }))
    expect(startSubtitle(tracks, french, "nld", "eng")?.key).toBe("nl")
  })

  it("starts pictures the player draws by themselves, after text, but not where they'd be drawn in", () => {
    const pgs = track("pgs", {
      text: false,
      burnable: true,
      pictures: true,
      language: "nld",
      label: "Dutch",
    })
    const forced = track("f", {
      text: false,
      burnable: true,
      pictures: true,
      forced: true,
      label: "English (Forced)",
    })
    expect(startSubtitle([pgs], null, "nld", "eng")?.key).toBe("pgs")
    expect(
      startSubtitle(
        [pgs, track("nl", { language: "nld", label: "Dutch" })],
        null,
        "nld",
        "eng"
      )?.key
    ).toBe("nl")
    expect(startSubtitle([pgs], null, "nld", "eng", true)).toBeUndefined()
    // A forced picture track in the audio's language costs nothing now.
    expect(startSubtitle([forced], null, "off", "eng")?.key).toBe("f")
    expect(trackFor([forced], choiceOf(forced))?.key).toBe("f")
    expect(trackFor([forced], choiceOf(forced), true)).toBeUndefined()
  })
})
