import type { components } from "@/api/schema"

type Track = components["schemas"]["PlaybackSubtitle"]
export type SubtitleChoice = components["schemas"]["SubtitleChoice"]

/** How a pick is kept for the show: the track as it's described, since each episode's tracks have their own keys. */
export function choiceOf(track: Track | undefined): SubtitleChoice {
  return track
    ? {
        off: false,
        language: track.language,
        label: track.label,
        forced: track.forced,
      }
    : { off: true, language: null, label: null, forced: false }
}

/**
 * The track in this episode that matches the show's choice: the same language (or none, as both) and label, else the
 * same language, forced as it was. Text before picture subtitles (those need a transcode); a disc's own and forced
 * picture tracks never.
 */
export function trackFor(
  tracks: Track[],
  choice: SubtitleChoice
): Track | undefined {
  if (choice.off) return undefined
  const usable = tracks.filter(
    (t) =>
      t.discStream == null &&
      t.language === choice.language &&
      t.forced === choice.forced &&
      (t.text || (t.burnable && !t.forced))
  )
  const ordered = [
    ...usable.filter((t) => t.text),
    ...usable.filter((t) => !t.text),
  ]
  return ordered.find((t) => t.label === choice.label) ?? ordered[0]
}

/**
 * Where subtitles start: the show's choice when this episode has that track, else a forced track in the audio's
 * language, else (unless the show's choice or this device's is off) this device's language.
 */
export function startSubtitle(
  tracks: Track[],
  choice: SubtitleChoice | null,
  /** This device's language ("off" when none). */
  preferred: string,
  audioLanguage: string | null | undefined
): Track | undefined {
  const chosen = choice && trackFor(tracks, choice)
  if (chosen) return chosen
  const text = tracks.filter((t) => t.text)
  const forced = text.find(
    (t) => t.forced && t.language && t.language === audioLanguage
  )
  if (forced) return forced
  if (choice?.off || preferred === "off") return undefined
  return (
    text.find((t) => t.language === preferred && !t.forced) ??
    text.find((t) => t.language === preferred)
  )
}
