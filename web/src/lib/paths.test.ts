import { describe, expect, it } from "vitest"
import { isAbsolutePath, lastSegment, pathSegments } from "./paths"

describe("server paths", () => {
  it("knows full paths on Linux and Windows", () => {
    for (const path of [
      "/",
      "/media/films",
      "D:\\Films",
      "d:/films",
      "\\\\nas\\films\\Alien",
    ])
      expect(isAbsolutePath(path), path).toBe(true)
    for (const path of [
      "",
      "films",
      "D:",
      "D:films",
      "\\films",
      "\\\\nas",
      "http://x/y.xml",
    ])
      expect(isAbsolutePath(path), path).toBe(false)
  })

  it("splits at both separators", () => {
    expect(pathSegments("/media/films/")).toEqual(["media", "films"])
    expect(pathSegments("D:\\Films\\Alien")).toEqual(["D:", "Films", "Alien"])
    expect(lastSegment("\\\\nas\\films\\epg.xml")).toBe("epg.xml")
    expect(lastSegment("/")).toBe("/")
  })
})
