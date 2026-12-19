import type { LibraryOptions } from "@/lib/library-options"

/** The kinds of media the setup wizard asks for. */
export type SetupKind = "Movies" | "Shows" | "Music"
export type SetupStep = "welcome" | "account" | "media" | SetupKind | "ready"

/**
 * Where the setup wizard is, kept in the browser until its last page is finished: a reload, or opening the app again,
 * goes on there. Never the password.
 */
export interface SetupProgress {
  /** The account the wizard made; null before that. */
  userId: string | null
  step: SetupStep
  chosen: SetupKind[]
  /** A kind's folders, once they were filled in. */
  folders: Partial<Record<SetupKind, string[]>>
  /** A kind's options, once one was changed on its page. */
  options: Partial<Record<SetupKind, LibraryOptions>>
}

const KEY = "setup:progress"

export function loadSetupProgress(): SetupProgress | null {
  try {
    return JSON.parse(localStorage.getItem(KEY) ?? "null") as SetupProgress
  } catch {
    return null
  }
}

export function saveSetupProgress(progress: SetupProgress) {
  try {
    localStorage.setItem(KEY, JSON.stringify(progress))
  } catch {
    // Storage is full or off: a reload leaves the wizard.
  }
}

export function clearSetupProgress() {
  try {
    localStorage.removeItem(KEY)
  } catch {
    // See above.
  }
}

/** Whether this account is still in the wizard (in this browser). */
export function isSettingUp(userId: string) {
  return loadSetupProgress()?.userId === userId
}

/**
 * The wizard just started the first scans: the homepage opens the tasks menu once, which shows where their progress is.
 * In memory only, so a reload doesn't open it again.
 */
export const firstScans = { started: false }
