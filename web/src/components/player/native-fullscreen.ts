import { useEffect, useRef, useState, type RefObject } from "react"
import type { Cue } from "./subtitles"

type IosVideo = HTMLVideoElement & { webkitEnterFullscreen?: () => void }

/** Whether full screen is the system's own video player (iPhones: no element full screen), where only the picture shows. */
export function systemFullscreen() {
  return !(
    document.fullscreenEnabled && document.documentElement.requestFullscreen
  )
}

/**
 * Full screen: the whole page where the browser can (so our controls and menus stay), else the system's own video
 * player. iPhone browsers (all WebKit) have no element full screen, only the latter.
 */
export function toggleFullscreen(video: HTMLVideoElement | null) {
  if (document.fullscreenElement) {
    void document.exitFullscreen()
    return
  }
  if (
    document.fullscreenEnabled &&
    document.documentElement.requestFullscreen
  ) {
    void document.documentElement.requestFullscreen().catch(() => {})
    return
  }
  try {
    ;(video as IosVideo | null)?.webkitEnterFullscreen?.()
  } catch {
    // Not ready yet (no metadata): nothing to show full screen.
  }
}

/** A subtitle track as the system's player lists it. */
export type NativeTrack = {
  key: string
  label: string
  language: string | null
}

/** A BCP 47 tag for a track's ISO 639-2 code ("eng" → "en"), so the system's menu can name the language. */
function tagOf(code: string | null) {
  if (!code) return ""
  try {
    return Intl.getCanonicalLocales(code)[0] ?? ""
  } catch {
    return ""
  }
}

/** Shows the track with this key (none for null) and turns the others off. */
function showOnly(native: Map<string, TextTrack>, key: string | null) {
  for (const [k, track] of native) {
    const mode = k === key ? "showing" : "disabled"
    if (track.mode !== mode) track.mode = mode
  }
}

/**
 * The iPhone's video player shows neither our overlay nor our menus, and its own subtitle menu lists the video's text
 * tracks. So where full screen is the system's, each subtitle the player offers becomes a native text track (made
 * once: they can't be removed, and the player is remounted for another file). While that player is open the chosen
 * one shows the current cues (shifted by the stream's offset, like the overlay) and one picked in its menu, or Off,
 * is picked in ours; meanwhile they're all off (our overlay draws them). Returns whether it's open.
 */
export function useNativeFullscreenTracks(
  videoRef: RefObject<HTMLVideoElement | null>,
  tracks: NativeTrack[],
  /** The chosen subtitle's key (text, or drawn in), null for off. */
  selected: string | null,
  cues: Cue[],
  offset: number,
  pick: (key: string | null) => void
) {
  const [open, setOpen] = useState(false)
  const made = useRef<Map<string, TextTrack> | null>(null)
  const latest = useRef({ open, selected, pick })
  useEffect(() => {
    latest.current = { open, selected, pick }
  })

  useEffect(() => {
    const v = videoRef.current
    if (!v) return
    const begin = () => setOpen(true)
    const end = () => setOpen(false)
    v.addEventListener("webkitbeginfullscreen", begin)
    v.addEventListener("webkitendfullscreen", end)
    return () => {
      v.removeEventListener("webkitbeginfullscreen", begin)
      v.removeEventListener("webkitendfullscreen", end)
    }
  }, [videoRef])

  useEffect(() => {
    const v = videoRef.current
    if (!v || !systemFullscreen()) return
    // WebKit's menu can leave out a second track in a language it lists: those go without one (their labels say it).
    const tagged = new Set<string>()
    made.current ??= new Map(
      tracks.map((t) => {
        let tag = tagOf(t.language)
        if (tagged.has(tag)) tag = ""
        else if (tag) tagged.add(tag)
        const track = v.addTextTrack("subtitles", t.label, tag)
        track.mode = "disabled"
        return [t.key, track]
      })
    )
    const native = made.current
    // Our own mode changes come back here too, and match what's chosen by then.
    const onChange = () => {
      const { open, selected, pick } = latest.current
      if (!open) {
        showOnly(native, null)
        return
      }
      let showing: string | null = null
      for (const [key, track] of native)
        if (track.mode === "showing") showing = key
      if (showing !== selected) pick(showing)
    }
    v.textTracks.addEventListener("change", onChange)
    return () => v.textTracks.removeEventListener("change", onChange)
  }, [videoRef, tracks])

  useEffect(() => {
    if (made.current) showOnly(made.current, open ? selected : null)
  }, [open, selected, tracks])

  useEffect(() => {
    const track = open && selected ? made.current?.get(selected) : undefined
    if (!track) return
    // Cues can only be read and changed when the track isn't disabled: it's showing here.
    for (const cue of Array.from(track.cues ?? [])) track.removeCue(cue)
    for (const c of cues)
      if (c.end > offset)
        track.addCue(
          new VTTCue(Math.max(0, c.start - offset), c.end - offset, c.text)
        )
  }, [open, selected, cues, offset, tracks])

  return open
}
