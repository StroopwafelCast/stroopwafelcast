import { describe, expect, it } from "vitest"
import { formatCode, linkUrl, normalizeCode, qrPath } from "./sign-in-code"

describe("sign-in codes", () => {
  it("normalizes what was typed, as the server does", () => {
    expect(normalizeCode("K7M4QX")).toBe("K7M4QX")
    expect(normalizeCode("k7m-4qx")).toBe("K7M4QX")
    expect(normalizeCode(" K7M 4QX ")).toBe("K7M4QX")
    expect(normalizeCode("K7M4Q")).toBeNull()
    expect(normalizeCode("K7M4QXA")).toBeNull()
    expect(normalizeCode("K7M4Q0")).toBeNull() // 0 isn't in the alphabet
    expect(normalizeCode("")).toBeNull()
  })

  it("shows a code in two halves and links to it", () => {
    expect(formatCode("K7M4QX")).toBe("K7M-4QX")
    expect(linkUrl("http://192.168.1.10:8097", "K7M4QX")).toBe(
      "http://192.168.1.10:8097/link?code=K7M4QX"
    )
  })

  it("draws a QR code with its quiet zone", () => {
    const { path, size } = qrPath("http://192.168.1.10:8097/link?code=K7M4QX")
    // Version 3 at level M is 29 modules, plus 2 on each side.
    expect(size).toBeGreaterThanOrEqual(25)
    expect(path.startsWith("M")).toBe(true)
    // The quiet zone stays white: nothing drawn in the first two rows or columns.
    const squares = [...path.matchAll(/M(\d+) (\d+)/g)].map((m) => [
      Number(m[1]),
      Number(m[2]),
    ])
    expect(squares.length).toBeGreaterThan(100)
    expect(squares.every(([x, y]) => x >= 2 && y >= 2)).toBe(true)
    expect(squares.every(([x, y]) => x < size - 2 && y < size - 2)).toBe(true)
  })
})
