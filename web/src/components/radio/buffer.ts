import type { components } from "@/api/schema"

export type RadioBuffer = components["schemas"]["RadioBuffer"]

/** How much sound a station starts with, kept per device: it is about this device's network. */
const KEY = "stroopwafelcast.radio.buffer"

export function storedBuffer(): RadioBuffer {
  try {
    return localStorage.getItem(KEY) === "Small" ? "Small" : "Normal"
  } catch {
    return "Normal"
  }
}

export function saveBuffer(buffer: RadioBuffer) {
  try {
    localStorage.setItem(KEY, buffer)
  } catch {
    // Private mode or blocked storage: it lasts until reload.
  }
}
