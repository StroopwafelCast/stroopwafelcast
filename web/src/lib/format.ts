const TICKS_PER_MINUTE = 600_000_000

/** "1 show", "16 shows". */
export function plural(count: number, one: string, many = `${one}s`) {
  return `${count} ${count === 1 ? one : many}`
}

/** "1h 56m", "43m". */
export function formatRuntime(ticks: number | null | undefined) {
  if (!ticks) return ""
  const minutes = Math.round(ticks / TICKS_PER_MINUTE)
  if (minutes < 60) return `${minutes}m`
  return `${Math.floor(minutes / 60)}h ${String(minutes % 60).padStart(2, "0")}m`
}

/** Whole minutes, or undefined below one minute (nothing worth showing). */
export function runtimeMinutes(ticks: number | null | undefined) {
  const minutes = ticks ? Math.round(ticks / TICKS_PER_MINUTE) : 0
  return minutes >= 1 ? minutes : undefined
}

/** "4.2 GB". */
export function formatBytes(bytes: number) {
  const units = ["B", "KB", "MB", "GB", "TB"]
  let value = bytes
  let unit = 0
  while (value >= 1000 && unit < units.length - 1) {
    value /= 1000
    unit++
  }
  return `${value.toFixed(value < 10 && unit > 0 ? 1 : 0)} ${units[unit]}`
}

const dateFormat = new Intl.DateTimeFormat(undefined, {
  day: "numeric",
  month: "short",
  year: "numeric",
})

export function formatDate(value: string | null | undefined) {
  return value ? dateFormat.format(new Date(value)) : ""
}

/** A calendar date without a time ("2006-07-07" from the API), shown as that day in any time zone. */
export function formatDay(value: string | null | undefined) {
  if (!value) return ""
  const [y, m, d] = value.split("-").map(Number)
  return dateFormat.format(new Date(y, m - 1, d))
}

const relative = new Intl.RelativeTimeFormat(undefined, { numeric: "auto" })

/** "3 minutes ago", "yesterday". */
export function formatRelative(value: string | null | undefined) {
  if (!value) return ""
  const seconds = (new Date(value).getTime() - Date.now()) / 1000
  const steps: [Intl.RelativeTimeFormatUnit, number][] = [
    ["second", 60],
    ["minute", 60],
    ["hour", 24],
    ["day", 30],
    ["month", 12],
  ]
  let amount = seconds
  for (const [unit, size] of steps) {
    if (Math.abs(amount) < size)
      return relative.format(Math.round(amount), unit)
    amount /= size
  }
  return relative.format(Math.round(amount), "year")
}

/** A guide programme's episode: "S01E04 · Triangular Diplomacy", "E12", or only the episode title; "" when it has none. */
export function programmeEpisode(p: {
  season?: number | null
  episode?: number | null
  subTitle?: string | null
}) {
  const code =
    (p.season != null ? `S${String(p.season).padStart(2, "0")}` : "") +
    (p.episode != null ? `E${String(p.episode).padStart(2, "0")}` : "")
  return [code, p.subTitle].filter(Boolean).join(" · ")
}

/** "S01E04", "S07E15–E16", "S05 · unnumbered". */
export function episodeLabel(item: {
  seasonNumber?: number | null
  episodeNumber?: number | null
  episodeNumberEnd?: number | null
}) {
  const season = `S${String(item.seasonNumber ?? 0).padStart(2, "0")}`
  if (item.episodeNumber == null) return `${season} · unnumbered`
  const episode = `E${String(item.episodeNumber).padStart(2, "0")}`
  const end =
    item.episodeNumberEnd != null
      ? `–E${String(item.episodeNumberEnd).padStart(2, "0")}`
      : ""
  return `${season}${episode}${end}`
}

export const TICKS_PER_SECOND = 10_000_000

export const ticksToSeconds = (ticks: number) => ticks / TICKS_PER_SECOND
export const secondsToTicks = (seconds: number) =>
  Math.round(seconds * TICKS_PER_SECOND)

/** A player clock: "4:05", "1:02:13". */
export function formatClock(seconds: number) {
  const s = Math.max(0, Math.floor(seconds))
  const h = Math.floor(s / 3600)
  const m = Math.floor((s % 3600) / 60)
  const sec = String(s % 60).padStart(2, "0")
  return h > 0 ? `${h}:${String(m).padStart(2, "0")}:${sec}` : `${m}:${sec}`
}

const timeOfDay = new Intl.DateTimeFormat(undefined, {
  hour: "numeric",
  minute: "2-digit",
})

/** "21:30" (or "09:30 PM", by the browser's locale), in the browser's time zone. */
export function formatTimeOfDay(value: string | Date) {
  return timeOfDay.format(typeof value === "string" ? new Date(value) : value)
}

const dayName = new Intl.DateTimeFormat(undefined, {
  weekday: "short",
  day: "numeric",
  month: "short",
})
const relativeDay = new Intl.RelativeTimeFormat(undefined, { numeric: "auto" })

/** "Today", "Tomorrow", else "Tue 10 Nov", for a local midnight. */
export function formatDayName(day: Date) {
  const today = new Date()
  today.setHours(0, 0, 0, 0)
  const diff = Math.round((day.getTime() - today.getTime()) / 86_400_000)
  if (diff >= -1 && diff <= 1) {
    const text = relativeDay.format(diff, "day")
    return text.charAt(0).toUpperCase() + text.slice(1)
  }
  return dayName.format(day)
}

/** A message's first sentence ("No channels found."), or what comes before its first colon: a badge's short text. */
export function firstSentence(text: string) {
  const match = /^(.+?)(?:(\.)\s|:\s)/.exec(text)
  return match ? match[1] + (match[2] ?? "") : text
}

/** "Today 20:30", "Tue 10 Nov 20:30": when something airs or aired, in the browser's time zone. */
export function formatWhen(value: string) {
  const day = new Date(value)
  day.setHours(0, 0, 0, 0)
  return `${formatDayName(day)} ${formatTimeOfDay(value)}`
}
