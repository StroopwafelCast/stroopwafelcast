/**
 * Who has the lock screen and media keys: the radio or music (the film and TV players take them while they're open
 * and clear their handlers when they close). Only the owner clears the metadata, so the radio stopping because music
 * started doesn't wipe music's.
 */
export type MediaSessionOwner = "radio" | "music"

let owner: MediaSessionOwner | null = null

export function claimMediaSession(who: MediaSessionOwner) {
  owner = who
}

/** Clears the lock screen when `who` still has it. */
export function releaseMediaSession(who: MediaSessionOwner) {
  if (owner !== who) return
  owner = null
  if ("mediaSession" in navigator) navigator.mediaSession.metadata = null
}

export function mediaSessionOwner() {
  return owner
}
