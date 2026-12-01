import type { Schemas } from "@/api/client"

export type Chapter = Schemas["PlaybackChapter"]

/** Previous chapter goes to the start of the current one when playback is further into it than this. */
const RESTART_AFTER = 3

/** The chapter playing at `t` (the last one starting at or before it); -1 before the first. */
export function chapterAt(chapters: Chapter[], t: number) {
  let index = -1
  for (let i = 0; i < chapters.length; i++)
    if (chapters[i].start <= t + 0.001) index = i
  return index
}

/** Its title, or "Chapter 3" when the file names none. */
export function chapterTitle(chapters: Chapter[], index: number) {
  return chapters[index]?.title ?? `Chapter ${index + 1}`
}

/** Where the next chapter starts, or null in the last one. */
export function nextChapter(chapters: Chapter[], t: number) {
  return chapters[chapterAt(chapters, t) + 1]?.start ?? null
}

/** The start of this chapter when more than a few seconds in (like a CD player), else of the one before. */
export function previousChapter(chapters: Chapter[], t: number) {
  const index = chapterAt(chapters, t)
  if (index < 0) return null
  if (t - chapters[index].start > RESTART_AFTER) return chapters[index].start
  return chapters[Math.max(0, index - 1)].start
}
