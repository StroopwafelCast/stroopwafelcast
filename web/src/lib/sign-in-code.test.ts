import { describe, expect, it } from "vitest"
import {
  appLink,
  codeOfRedirect,
  formatCode,
  linkUrl,
  normalizeCode,
  qrPath,
  typeCode,
} from "./sign-in-code"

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

  it("puts the dash in while typing", () => {
    const type = (text: string) =>
      [...text].reduce((field, c) => typeCode(field + c, field), "")
    expect(type("k7")).toBe("K7")
    expect(type("k7m")).toBe("K7M-")
    expect(type("k7m4qx")).toBe("K7M-4QX")
    expect(type("k7m-4qx")).toBe("K7M-4QX") // typed with its dash
    expect(typeCode("k7m 4qx", "")).toBe("K7M-4QX") // pasted
    expect(typeCode("K7M-", "K7M-4")).toBe("K7M")
    expect(typeCode("K7M", "K7M-")).toBe("K7M")
    expect(typeCode("K7", "K7M")).toBe("K7")
    expect(type("k7m4qxab")).toBe("K7M-4QX") // full
    expect(typeCode("KA7M-4QX", "K7M-4QX")).toBe("K7M-4QX")
    expect(typeCode("k7m4qxab", "")).toBe("K7M-4QX")
    expect(typeCode("KM-4QX", "K7M-4QX")).toBe("KM4-QX") // one out of the middle
  })

  it("opens a code in the phone app, or stays on the page", () => {
    expect(appLink("K7M4QX", "http://media.test:8097/link?code=K7M4QX")).toBe(
      "intent://link?code=K7M4QX#Intent;scheme=stroopwafelcast;package=org.stroopwafelcast.app;" +
        "S.browser_fallback_url=http%3A%2F%2Fmedia.test%3A8097%2Flink%3Fcode%3DK7M4QX;end"
    )
  })

  it("finds a TV's code in the page asked for before signing in", () => {
    expect(codeOfRedirect("/link?code=k7m-4qx")).toBe("K7M4QX")
    expect(codeOfRedirect("/link?from=tv&code=K7M4QX")).toBe("K7M4QX")
    expect(codeOfRedirect("/link?code=nope")).toBeNull()
    expect(codeOfRedirect("/link")).toBeNull()
    expect(codeOfRedirect("/items/abc?code=K7M4QX")).toBeNull()
    expect(codeOfRedirect(undefined)).toBeNull()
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
