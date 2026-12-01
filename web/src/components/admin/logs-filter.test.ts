import { describe, expect, it } from "vitest"
import { filterLog, shortSource, type LogEntry } from "./logs-filter"

const entry = (
  offset: number,
  level: LogEntry["level"],
  message: string,
  extra: Partial<LogEntry> = {}
): LogEntry => ({
  offset,
  time: "2026-11-16T10:00:00Z",
  level,
  source: null,
  message,
  detail: null,
  ...extra,
})

const entries = [
  entry(0, "Information", "Scanning Films"),
  entry(1, "Warning", "TMDB answered 503", {
    source: "StroopwafelCast.Core.Metadata.Tmdb.TmdbClient",
  }),
  entry(2, "Error", "Hosting failed to start", {
    detail: "System.IO.IOException: address already in use",
  }),
  entry(3, "Fatal", "Stopped"),
  entry(4, "Debug", "Proxy request"),
]

describe("filterLog", () => {
  it("keeps everything for all levels and no search", () => {
    expect(filterLog(entries, "all", "  ")).toHaveLength(5)
  })

  it("keeps warnings and worse, or errors and worse", () => {
    expect(filterLog(entries, "warnings", "").map((e) => e.offset)).toEqual([
      1, 2, 3,
    ])
    expect(filterLog(entries, "errors", "").map((e) => e.offset)).toEqual([
      2, 3,
    ])
  })

  it("searches the message, the source and the detail, every word, ignoring case", () => {
    expect(
      filterLog(entries, "all", "tmdbclient").map((e) => e.offset)
    ).toEqual([1])
    expect(filterLog(entries, "all", "ADDRESS ioexception")).toHaveLength(1)
    expect(filterLog(entries, "all", "scanning tmdb")).toHaveLength(0)
  })

  it("combines the level and the search", () => {
    expect(filterLog(entries, "errors", "tmdb")).toHaveLength(0)
  })
})

describe("shortSource", () => {
  it("keeps the class name", () => {
    expect(shortSource("StroopwafelCast.Core.Scanning.LibraryScanner")).toBe(
      "LibraryScanner"
    )
    expect(shortSource("StroopwafelCast.Core.Hls.HlsStreams`1")).toBe(
      "HlsStreams"
    )
    expect(shortSource(null)).toBe("")
  })
})
