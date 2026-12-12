/**
 * Evening out songs' loudness (ReplayGain 2: the server's gains bring each song, or its album, to −18 LUFS).
 * Per song, per album, or automatically: the album's when the queue plays it in order (its songs keep their own
 * louder and quieter moments), else the song's.
 */

export type GainMode = "off" | "track" | "album" | "auto"

export const GAIN_MODES: { value: GainMode; label: string }[] = [
  { value: "auto", label: "Automatic" },
  { value: "track", label: "Per song" },
  { value: "album", label: "Per album" },
  { value: "off", label: "Off" },
]

/** What a song brings: its own gain and peak, its album's, and which album (older saved queues have none). */
export type GainTrack = {
  albumId: string
  trackGain?: number | null
  trackPeak?: number | null
  albumGain?: number | null
  albumPeak?: number | null
}

/** No song is turned up by more than this (a near-silent one would bring up its noise). */
export const MAX_BOOST_DB = 12

const KEY = "stroopwafelcast.music.gain"

export function storedGainMode(): GainMode {
  try {
    const v = localStorage.getItem(KEY)
    return GAIN_MODES.some((m) => m.value === v) ? (v as GainMode) : "auto"
  } catch {
    return "auto"
  }
}

export function saveGainMode(mode: GainMode) {
  try {
    localStorage.setItem(KEY, mode)
  } catch {
    // Private mode or blocked storage: it lasts until reload.
  }
}

/**
 * The gain (dB) and peak for the song at `index` of the queue (in play order). A song not measured yet gets the
 * queue's average, so it doesn't jump out between ones that were turned down. Null: leave it as it is.
 */
export function gainFor(
  tracks: GainTrack[],
  index: number,
  mode: GainMode,
  shuffled: boolean
): { db: number; peak: number | null } | null {
  const track = tracks[index]
  if (!track || mode === "off") return null
  const neighbour = (i: number) => tracks[i]?.albumId === track.albumId
  const album =
    mode === "album" ||
    (mode === "auto" &&
      !shuffled &&
      (neighbour(index - 1) || neighbour(index + 1)))
  if (album && track.albumGain != null)
    return { db: track.albumGain, peak: track.albumPeak ?? null }
  if (track.trackGain != null)
    return { db: track.trackGain, peak: track.trackPeak ?? null }
  const known = tracks
    .map((t) => t.trackGain)
    .filter((g): g is number => g != null)
  if (!known.length) return null
  return { db: known.reduce((a, b) => a + b, 0) / known.length, peak: null }
}

/**
 * The factor for a gain: turning down as far as it says, turning up at most `MAX_BOOST_DB` and never so far that the
 * loudest sample clips (a song that's at full scale already isn't turned up at all).
 */
export function gainFactor(gain: { db: number; peak: number | null } | null) {
  if (!gain) return 1
  const factor = 10 ** (Math.min(gain.db, MAX_BOOST_DB) / 20)
  if (factor <= 1 || !gain.peak || gain.peak <= 0) return factor
  return Math.max(1, Math.min(factor, 1 / gain.peak))
}
