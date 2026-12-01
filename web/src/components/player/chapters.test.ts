import { describe, expect, it } from "vitest"
import {
  chapterAt,
  chapterTitle,
  nextChapter,
  previousChapter,
} from "./chapters"

const chapters = [
  { start: 0, title: "Opening" },
  { start: 300, title: null },
  { start: 1500, title: "End Credits" },
]

describe("chapters", () => {
  it("finds the chapter playing and names it", () => {
    expect(chapterAt(chapters, 0)).toBe(0)
    expect(chapterAt(chapters, 299.9)).toBe(0)
    expect(chapterAt(chapters, 300)).toBe(1)
    expect(chapterAt([{ start: 5, title: null }], 1)).toBe(-1)
    expect(chapterTitle(chapters, 1)).toBe("Chapter 2")
    expect(chapterTitle(chapters, 0)).toBe("Opening")
  })

  it("goes to the next chapter, none after the last", () => {
    expect(nextChapter(chapters, 10)).toBe(300)
    expect(nextChapter(chapters, 1600)).toBeNull()
  })

  it("goes back to the start of this chapter, or the one before right after a start", () => {
    expect(previousChapter(chapters, 400)).toBe(300)
    expect(previousChapter(chapters, 302)).toBe(0)
    expect(previousChapter(chapters, 1)).toBe(0)
  })
})
