import type { Schemas } from "@/api/client"

export type LogEntry = Schemas["LogEntry"]
export type LogLevel = LogEntry["level"]
/** The Logs tab's level choice (also `?level=` in the URL). */
export type LogLevelFilter = "all" | "warnings" | "errors"

const RANK: Record<LogLevel, number> = {
  Verbose: 0,
  Debug: 1,
  Information: 2,
  Warning: 3,
  Error: 4,
  Fatal: 5,
}

const MIN: Record<LogLevelFilter, number> = { all: 0, warnings: 3, errors: 4 }

/** Each entry's searchable text, lower-cased once (filtering runs on every keystroke over thousands of entries). */
const texts = new WeakMap<LogEntry, string>()

function textOf(entry: LogEntry) {
  let text = texts.get(entry)
  if (text === undefined) {
    text =
      `${entry.message}\n${entry.source ?? ""}\n${entry.detail ?? ""}`.toLocaleLowerCase()
    texts.set(entry, text)
  }
  return text
}

/**
 * The entries at or above the level whose message, source or detail contain every word of the search (ignoring
 * case), in their order.
 */
export function filterLog(
  entries: readonly LogEntry[],
  level: LogLevelFilter,
  search: string
): LogEntry[] {
  const min = MIN[level]
  const words = search.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean)
  return entries.filter(
    (e) =>
      RANK[e.level] >= min &&
      (words.length === 0 || words.every((w) => textOf(e).includes(w)))
  )
}

/** `StroopwafelCast.Core.Scanning.LibraryScanner` → `LibraryScanner`. */
export function shortSource(source: string | null | undefined) {
  if (!source) return ""
  const plain = source.replace(/[`<].*$/, "")
  return plain.slice(plain.lastIndexOf(".") + 1)
}

/** The three letters the file uses, which the list shows too. */
export const LEVEL_CODE: Record<LogLevel, string> = {
  Verbose: "VRB",
  Debug: "DBG",
  Information: "INF",
  Warning: "WRN",
  Error: "ERR",
  Fatal: "FTL",
}
