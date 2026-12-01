/** The volume of the radio and music (one setting for both: they never play at once), kept per device. */
const KEY = "stroopwafelcast.audio.volume"
/** Where the radio kept it before music came. */
const OLD_KEY = "stroopwafelcast.radio.volume"

export function storedVolume() {
  try {
    const v = Number(localStorage.getItem(KEY) ?? localStorage.getItem(OLD_KEY))
    return Number.isFinite(v) && v > 0 && v <= 1 ? v : 1
  } catch {
    return 1
  }
}

export function saveVolume(volume: number) {
  try {
    localStorage.setItem(KEY, String(volume))
  } catch {
    // Private mode or blocked storage: it lasts until reload.
  }
}
