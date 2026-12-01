import { describe, expect, it } from "vitest"
import { migrateLegacyStorage } from "./legacy-storage"

function fakeStorage(items: Record<string, string>): Storage {
  const map = new Map(Object.entries(items))
  return {
    get length() {
      return map.size
    },
    key: (i: number) => [...map.keys()][i] ?? null,
    getItem: (k: string) => map.get(k) ?? null,
    setItem: (k: string, v: string) => void map.set(k, v),
    removeItem: (k: string) => void map.delete(k),
    clear: () => map.clear(),
  }
}

describe("migrateLegacyStorage", () => {
  it("moves old keys without overwriting new ones", () => {
    const storage = fakeStorage({
      "marquee.theme": "light",
      "marquee.volume": "0.5",
      "stroopwafelcast.volume": "0.8",
      other: "kept",
    })
    migrateLegacyStorage(storage)
    expect(storage.getItem("stroopwafelcast.theme")).toBe("light")
    expect(storage.getItem("stroopwafelcast.volume")).toBe("0.8")
    expect(storage.getItem("marquee.theme")).toBeNull()
    expect(storage.getItem("marquee.volume")).toBeNull()
    expect(storage.getItem("other")).toBe("kept")
  })
})
