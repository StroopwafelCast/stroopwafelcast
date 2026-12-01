/**
 * Settings this browser saved before the app was renamed (theme, volume, TV mode, the music queue, ...), moved to the
 * new keys. Imported first in main.tsx, before anything reads them. Removed in 1.0.0.
 */
const OLD = "marquee."
const NEW = "stroopwafelcast."

export function migrateLegacyStorage(storage: Storage) {
  const keys: string[] = []
  for (let i = 0; i < storage.length; i++) {
    const key = storage.key(i)
    if (key?.startsWith(OLD)) keys.push(key)
  }
  for (const key of keys) {
    const renamed = NEW + key.slice(OLD.length)
    const value = storage.getItem(key)
    if (value !== null && storage.getItem(renamed) === null)
      storage.setItem(renamed, value)
    storage.removeItem(key)
  }
}

try {
  if (typeof localStorage !== "undefined") migrateLegacyStorage(localStorage)
} catch {
  // Storage blocked or full: the defaults apply.
}
