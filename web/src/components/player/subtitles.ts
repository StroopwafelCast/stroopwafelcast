/** A cue in file time (seconds). Text keeps <i>, <b>, <u> and colours (<c.yellow>); everything else is plain text. */
export type Cue = { start: number; end: number; text: string }

const TIMING =
  /^((?:\d+:)?\d{1,2}:\d{2}[.,]\d{1,3})\s+-->\s+((?:\d+:)?\d{1,2}:\d{2}[.,]\d{1,3})/

function seconds(value: string) {
  const parts = value.replace(",", ".").split(":").map(Number)
  return parts.reduce((total, part) => total * 60 + part, 0)
}

/**
 * Parses the WebVTT StroopwafelCast serves (its own SRT conversion and ffmpeg's). A cue cut off at the end of a file that's
 * still being extracted is skipped until the next fetch.
 */
export function parseVtt(vtt: string): Cue[] {
  const blocks = vtt.replace(/\r\n?/g, "\n").split(/\n{2,}/)
  const cues: Cue[] = []
  for (const [i, block] of blocks.entries()) {
    const lines = block.split("\n")
    const at = lines.findIndex((l) => TIMING.test(l))
    if (at < 0) continue
    const match = TIMING.exec(lines[at])!
    const text = lines
      .slice(at + 1)
      .join("\n")
      .trim()
    // The last block of an unfinished file may be incomplete.
    if (!text || (i === blocks.length - 1 && !vtt.endsWith("\n"))) continue
    cues.push({ start: seconds(match[1]), end: seconds(match[2]), text })
  }
  return cues.sort((a, b) => a.start - b.start)
}

/** The cues showing at time t (sorted by start; overlapping cues all show). */
export function activeCues(cues: Cue[], t: number): Cue[] {
  // The last cue starting at or before t, then walk back while cues may still overlap.
  let lo = 0
  let hi = cues.length - 1
  let last = -1
  while (lo <= hi) {
    const mid = (lo + hi) >> 1
    if (cues[mid].start <= t) {
      last = mid
      lo = mid + 1
    } else hi = mid - 1
  }
  const result: Cue[] = []
  for (let i = last; i >= 0 && i > last - 20; i--) {
    if (cues[i].end > t) result.unshift(cues[i])
  }
  return result
}

/** Parts of one cue that meet within this time (seconds) are the same cue. */
const SEAM = 0.1

/**
 * Adds a live channel's cues, sorted by start. A cue that goes on in the next segment comes in parts, one with each
 * segment: here they become one again, so it doesn't blink. Cues that come twice (a segment loaded again) are skipped.
 */
export function addCues(cues: Cue[], added: Cue[]): Cue[] {
  const list = [...cues]
  for (const cue of added) {
    let { start, end } = cue
    const same = (c: Cue) =>
      c.text === cue.text && c.start <= end + SEAM && c.end >= start - SEAM
    for (let i = list.length - 1; i >= 0; i--) {
      if (!same(list[i])) continue
      start = Math.min(start, list[i].start)
      end = Math.max(end, list[i].end)
      list.splice(i, 1)
    }
    list.push({ start, end, text: cue.text })
  }
  return list.sort((a, b) => a.start - b.start)
}

/** The colours of WebVTT that teletext gives speakers; white is the default. */
const COLOURS = ["yellow", "lime", "cyan", "red", "magenta", "blue"] as const
export type CueColour = (typeof COLOURS)[number]

export type CuePart = {
  text: string
  i?: boolean
  b?: boolean
  u?: boolean
  colour?: CueColour
}

const ENTITIES: Record<string, string> = {
  "&amp;": "&",
  "&lt;": "<",
  "&gt;": ">",
  "&nbsp;": " ",
  "&quot;": '"',
  "&#39;": "'",
  "&lrm;": "",
  "&rlm;": "",
}

/** Splits cue text into styled runs; tags other than i/b/u and colours (voice, other classes, ruby) are dropped, never rendered as HTML. */
export function cueParts(text: string): CuePart[] {
  const parts: CuePart[] = []
  const state = { i: false, b: false, u: false }
  let colour: CueColour | undefined
  for (const token of text.split(/(<\/?[^>]+>)/)) {
    const tag = /^<(\/?)([a-z]+)[^>]*>$/i.exec(token)
    if (tag) {
      const name = tag[2].toLowerCase()
      if (name === "i" || name === "b" || name === "u")
        state[name] = tag[1] !== "/"
      else if (name === "c")
        colour =
          tag[1] === "/"
            ? undefined
            : COLOURS.find((c) => token.slice(2, -1).split(".").includes(c))
      continue
    }
    if (!token) continue
    parts.push({
      text: token.replace(
        /&[a-z#0-9]+;/gi,
        (e) => ENTITIES[e.toLowerCase()] ?? e
      ),
      ...state,
      ...(colour && { colour }),
    })
  }
  return parts
}
