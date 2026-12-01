/**
 * The music queue (pure): what plays, in what order, and what comes next. Platenkast's rules (the user's own music
 * app): shuffle keeps the song that's playing and shuffles the rest behind it, and off goes back to the order it was
 * in; previous restarts a song more than 3 s in; at the end of the queue it stays on the last song, rewound.
 * Entries have keys of their own, so the same song can be queued twice.
 */

export type Repeat = "off" | "all" | "one"

export type QueueEntry<T> = { key: number; track: T }

export type QueueState<T> = {
  entries: QueueEntry<T>[]
  /** The order before shuffling, while shuffle is on. */
  original: QueueEntry<T>[] | null
  index: number
  repeat: Repeat
}

export type Random = () => number

/** Seconds into a song after which "previous" restarts it instead of going back. */
export const RESTART_AFTER = 3

let nextKey = 1
function entry<T>(track: T): QueueEntry<T> {
  return { key: nextKey++, track }
}

export function emptyQueue<T>(): QueueState<T> {
  return { entries: [], original: null, index: -1, repeat: "off" }
}

export function current<T>(q: QueueState<T>): T | null {
  return q.entries[q.index]?.track ?? null
}

/** Fisher–Yates with the given random source. */
export function shuffled<T>(
  items: readonly T[],
  random: Random = Math.random
): T[] {
  const out = [...items]
  for (let i = out.length - 1; i > 0; i--) {
    const j = Math.floor(random() * (i + 1))
    ;[out[i], out[j]] = [out[j], out[i]]
  }
  return out
}

/**
 * A new queue of these songs, playing the one at `at`. Shuffled: that one first (a random one when none was
 * chosen), the rest in random order behind it.
 */
export function start<T>(
  tracks: readonly T[],
  at: number | null,
  repeat: Repeat,
  shuffle = false,
  random: Random = Math.random
): QueueState<T> {
  const entries = tracks.map(entry)
  if (!entries.length) return { ...emptyQueue<T>(), repeat }
  if (!shuffle)
    return {
      entries,
      original: null,
      index: Math.min(Math.max(at ?? 0, 0), entries.length - 1),
      repeat,
    }
  const first = at ?? Math.floor(random() * entries.length)
  const rest = entries.filter((_, i) => i !== first)
  return {
    entries: [entries[first], ...shuffled(rest, random)],
    original: entries,
    index: 0,
    repeat,
  }
}

/** Skipping ahead (the next button): the next song, or the first with repeat all; null at the end. */
export function next<T>(q: QueueState<T>): QueueState<T> | null {
  if (q.index + 1 < q.entries.length) return { ...q, index: q.index + 1 }
  if (q.repeat === "all" && q.entries.length) return { ...q, index: 0 }
  return null
}

/**
 * A song played to its end: the same one again with repeat one, else the next. `stop`: the queue is done (it
 * stays on the last song, rewound).
 */
export function ended<T>(q: QueueState<T>): {
  state: QueueState<T>
  stop: boolean
  again: boolean
} {
  if (q.repeat === "one") return { state: q, stop: false, again: true }
  const following = next(q)
  return following
    ? { state: following, stop: false, again: false }
    : { state: q, stop: true, again: false }
}

/** The previous button: back to the start of this song when more than 3 s in (or at the first song), else the one before. */
export function previous<T>(
  q: QueueState<T>,
  position: number
): { state: QueueState<T>; restart: boolean } {
  if (position > RESTART_AFTER || q.index <= 0)
    return { state: q, restart: true }
  return { state: { ...q, index: q.index - 1 }, restart: false }
}

export function jump<T>(q: QueueState<T>, index: number): QueueState<T> {
  return index >= 0 && index < q.entries.length ? { ...q, index } : q
}

/** Right after the song that's playing (and in the original order too, when shuffled). */
export function playNext<T>(
  q: QueueState<T>,
  tracks: readonly T[]
): QueueState<T> {
  if (q.index < 0) return start(tracks, 0, q.repeat)
  const added = tracks.map(entry)
  const entries = [
    ...q.entries.slice(0, q.index + 1),
    ...added,
    ...q.entries.slice(q.index + 1),
  ]
  let original = q.original
  if (original) {
    const at = original.findIndex((e) => e.key === q.entries[q.index].key)
    original = [
      ...original.slice(0, at + 1),
      ...added,
      ...original.slice(at + 1),
    ]
  }
  return { ...q, entries, original }
}

/** At the end of the queue. */
export function add<T>(q: QueueState<T>, tracks: readonly T[]): QueueState<T> {
  if (q.index < 0) return start(tracks, 0, q.repeat)
  const added = tracks.map(entry)
  return {
    ...q,
    entries: [...q.entries, ...added],
    original: q.original ? [...q.original, ...added] : null,
  }
}

/** Takes a song out of the queue; the one playing can't be. */
export function remove<T>(q: QueueState<T>, key: number): QueueState<T> {
  const at = q.entries.findIndex((e) => e.key === key)
  if (at < 0 || at === q.index) return q
  return {
    ...q,
    entries: q.entries.filter((e) => e.key !== key),
    original: q.original?.filter((e) => e.key !== key) ?? null,
    index: at < q.index ? q.index - 1 : q.index,
  }
}

/** Moves the song with this key to be right after the one with `afterKey` (null: first), keeping what's playing. */
export function move<T>(
  q: QueueState<T>,
  key: number,
  afterKey: number | null
): QueueState<T> {
  const moving = q.entries.find((e) => e.key === key)
  if (!moving || key === afterKey) return q
  const playing = q.entries[q.index]
  const rest = q.entries.filter((e) => e.key !== key)
  const at =
    afterKey == null ? 0 : rest.findIndex((e) => e.key === afterKey) + 1
  if (afterKey != null && at === 0) return q
  const entries = [...rest.slice(0, at), moving, ...rest.slice(at)]
  return { ...q, entries, index: entries.indexOf(playing) }
}

/** On: the song that's playing stays and the rest are shuffled behind it. Off: the order it was in, carrying on. */
export function toggleShuffle<T>(
  q: QueueState<T>,
  random: Random = Math.random
): QueueState<T> {
  const playing = q.entries[q.index]
  if (!playing) return q
  if (q.original) {
    const entries = q.original
    return {
      ...q,
      entries,
      original: null,
      index: Math.max(0, entries.indexOf(playing)),
    }
  }
  const rest = q.entries.filter((_, i) => i !== q.index)
  return {
    ...q,
    entries: [playing, ...shuffled(rest, random)],
    original: q.entries,
    index: 0,
  }
}

export function cycleRepeat<T>(q: QueueState<T>): QueueState<T> {
  const repeat: Repeat =
    q.repeat === "off" ? "all" : q.repeat === "all" ? "one" : "off"
  return { ...q, repeat }
}

/** What's still to come after the song that's playing. */
export function upNext<T>(q: QueueState<T>): QueueEntry<T>[] {
  return q.entries.slice(q.index + 1)
}
