import { useLayoutEffect, useMemo, useRef, useState } from "react"
import { useWindowVirtualizer } from "@tanstack/react-virtual"
import { $api } from "@/api/client"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Empty, EmptyHeader, EmptyTitle } from "@/components/ui/empty"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { Toggle } from "@/components/ui/toggle"
import { formatBytes } from "@/lib/format"
import { ArrowDownIcon, ChevronRightIcon, DownloadIcon } from "@/lib/icons"
import {
  filterLog,
  LEVEL_CODE,
  shortSource,
  type LogEntry,
  type LogLevelFilter,
} from "./logs-filter"
import { useLogTail } from "./use-log-tail"

const LATEST = "latest"
const ROW = 18

const LEVELS: { value: LogLevelFilter; label: string }[] = [
  { value: "all", label: "All levels" },
  { value: "warnings", label: "Warnings and errors" },
  { value: "errors", label: "Errors" },
]

const time = new Intl.DateTimeFormat(undefined, {
  hour: "2-digit",
  minute: "2-digit",
  second: "2-digit",
  fractionalSecondDigits: 3,
  hour12: false,
})
const weekday = new Intl.DateTimeFormat(undefined, {
  weekday: "short",
  day: "numeric",
  month: "short",
})

/** "Today", "Yesterday", "Fri 14 Nov" for a log file's day ("2026-11-14"). */
function dayLabel(day: string) {
  const [y, m, d] = day.split("-").map(Number)
  const date = new Date(y, m - 1, d)
  const today = new Date()
  today.setHours(0, 0, 0, 0)
  const days = Math.round((today.getTime() - date.getTime()) / 86_400_000)
  return days === 0 ? "Today" : days === 1 ? "Yesterday" : weekday.format(date)
}

const LEVEL_CLASS: Record<LogEntry["level"], string> = {
  Verbose: "text-muted-foreground/70",
  Debug: "text-muted-foreground/70",
  Information: "text-muted-foreground",
  Warning: "text-amber-600 dark:text-amber-400",
  Error: "text-destructive",
  Fatal: "text-destructive",
}

/** Whether the page is scrolled to (near) its end. */
const atBottom = () =>
  window.innerHeight + window.scrollY >=
  document.documentElement.scrollHeight - 8

/**
 * The server's log, a day at a time: the newest file followed live (new lines appear at the bottom while the page is
 * scrolled to it), filtered by level and text, downloadable as the file or every day zipped.
 */
export function LogsPanel({
  level,
  onLevelChange,
}: {
  level: LogLevelFilter
  onLevelChange: (level: LogLevelFilter) => void
}) {
  const files = $api.useQuery("get", "/api/system/logs", undefined, {
    refetchInterval: 30_000,
  })
  const [chosen, setChosen] = useState(LATEST)
  const [follow, setFollow] = useState(true)
  const [search, setSearch] = useState("")
  const [open, setOpen] = useState<ReadonlySet<number>>(new Set())

  const newest = files.data?.[0]?.name
  const name =
    chosen === LATEST
      ? newest
      : (files.data?.find((f) => f.name === chosen)?.name ?? newest)
  const tail = useLogTail(name, follow)
  const shown = useMemo(
    () => (tail.entries ? filterLog(tail.entries, level, search) : []),
    [tail.entries, level, search]
  )
  // Files from before the category was written have none: no empty column then.
  const sources = useMemo(() => shown.some((e) => e.source), [shown])

  const dayItems = [
    ...(files.data ?? []).map((f, i) => ({
      value: i === 0 ? LATEST : f.name,
      label: `${dayLabel(f.day)}${f.name.includes("_") ? ` (${f.name.slice(f.name.indexOf("_") + 1)})` : ""}`,
      size: f.size,
    })),
  ]

  // The list scrolls with the page; it starts where it is on the page.
  const listRef = useRef<HTMLDivElement>(null)
  const [margin, setMargin] = useState(0)
  const loaded = tail.entries !== undefined
  useLayoutEffect(() => {
    const list = listRef.current
    if (!list) return
    const measure = () =>
      setMargin(list.getBoundingClientRect().top + window.scrollY)
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(document.body)
    return () => observer.disconnect()
  }, [loaded])

  const virtualizer = useWindowVirtualizer({
    count: shown.length,
    estimateSize: () => ROW,
    overscan: 20,
    scrollMargin: margin,
    getItemKey: (i) => shown[i].offset,
  })

  // Pinned to the end while the page is scrolled there: new lines (and rows measured taller than estimated) keep it
  // there; scrolling up lets go, scrolling back down takes hold again.
  const pinned = useRef(true)
  useLayoutEffect(() => {
    const onScroll = () => {
      pinned.current = atBottom()
    }
    window.addEventListener("scroll", onScroll, { passive: true })
    return () => window.removeEventListener("scroll", onScroll)
  }, [])
  useLayoutEffect(() => {
    if (pinned.current && shown.length > 0)
      window.scrollTo({ top: document.documentElement.scrollHeight })
  })
  // Another file, level or search starts at its end again.
  useLayoutEffect(() => {
    pinned.current = true
  }, [name, level, search])

  // Earlier entries go above: the page moves down by what they add, so what's on screen stays put.
  const heightBefore = useRef<number | null>(null)
  const loadEarlier = () => {
    pinned.current = false
    heightBefore.current = document.documentElement.scrollHeight
    void tail.loadEarlier()
  }
  useLayoutEffect(() => {
    if (heightBefore.current === null || tail.loadingEarlier) return
    window.scrollBy(
      0,
      document.documentElement.scrollHeight - heightBefore.current
    )
    heightBefore.current = null
  }, [tail.loadingEarlier, tail.entries])

  const toggle = (offset: number) =>
    setOpen((o) => {
      const next = new Set(o)
      if (!next.delete(offset)) next.add(offset)
      return next
    })

  if (files.data?.length === 0)
    return (
      <div className="p-4">
        <Empty className="border">
          <EmptyHeader>
            <EmptyTitle>No log files yet</EmptyTitle>
          </EmptyHeader>
        </Empty>
      </div>
    )

  return (
    <section className="flex flex-col pb-4">
      <div className="sticky top-10 z-10 flex flex-wrap items-center gap-1.5 border-b bg-background px-4 py-2">
        <Select
          items={dayItems}
          value={chosen === LATEST || !name || name === newest ? LATEST : name}
          onValueChange={(v) => v && setChosen(v)}
        >
          <SelectTrigger size="sm" className="w-36" aria-label="Day">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {dayItems.map((d) => (
              <SelectItem key={d.value} value={d.value}>
                <span className="flex w-full items-center justify-between gap-3">
                  {d.label}
                  <span className="text-muted-foreground tabular-nums">
                    {formatBytes(d.size)}
                  </span>
                </span>
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Select
          items={LEVELS}
          value={level}
          onValueChange={(v) => v && onLevelChange(v as LogLevelFilter)}
        >
          <SelectTrigger size="sm" className="w-40" aria-label="Level">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {LEVELS.map((l) => (
              <SelectItem key={l.value} value={l.value}>
                {l.label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Input
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          placeholder="Search the log"
          aria-label="Search the log"
          className="h-6 min-w-32 flex-1 sm:max-w-64"
        />
        <Toggle
          size="sm"
          variant="outline"
          pressed={follow}
          onPressedChange={setFollow}
          aria-label="Follow new lines"
          data-testid="logs-follow"
        >
          <Icon icon={ArrowDownIcon} />
          Follow
        </Toggle>
        <span className="ml-auto hidden text-[0.6875rem] text-muted-foreground tabular-nums sm:inline">
          {tail.entries &&
            (shown.length === tail.entries.length
              ? `${tail.entries.length.toLocaleString()} entries`
              : `${shown.length.toLocaleString()} of ${tail.entries.length.toLocaleString()}`)}
        </span>
        <DropdownMenu>
          <DropdownMenuTrigger
            render={
              <Button
                size="sm"
                variant="outline"
                className="ml-auto gap-1 sm:ml-0"
                aria-label="Download"
              />
            }
          >
            <Icon icon={DownloadIcon} data-icon="inline-start" />
            <span className="hidden sm:inline">Download</span>
            <Icon icon={ArrowDownIcon} data-icon="inline-end" />
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" className="w-40">
            {name && (
              <DropdownMenuItem
                render={
                  <a href={`/api/system/logs/${name}/download`} download />
                }
              >
                This day
              </DropdownMenuItem>
            )}
            <DropdownMenuItem
              render={<a href="/api/system/logs/download" download />}
            >
              Every day (zip)
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </div>

      {tail.error && !tail.entries ? (
        <p className="p-4 text-xs text-destructive">{tail.error.message}</p>
      ) : !tail.entries ? (
        <div className="flex flex-col gap-1 p-4">
          <Skeleton className="h-4 w-full" />
          <Skeleton className="h-4 w-5/6" />
          <Skeleton className="h-4 w-2/3" />
        </div>
      ) : (
        <>
          {tail.hasEarlier && (
            <div className="px-4 pt-2">
              <Button
                size="xs"
                variant="ghost"
                onClick={loadEarlier}
                disabled={tail.loadingEarlier}
              >
                Load earlier
              </Button>
            </div>
          )}
          {shown.length === 0 && (
            <p className="px-4 py-3 text-xs text-muted-foreground">
              {tail.entries.length === 0
                ? "Nothing logged yet."
                : "Nothing matches."}
            </p>
          )}
          <div
            ref={listRef}
            role="log"
            aria-label="Log"
            className="relative font-mono text-[0.6875rem] leading-4"
            style={{ height: virtualizer.getTotalSize() }}
            data-testid="log-entries"
          >
            {virtualizer.getVirtualItems().map((row) => {
              const entry = shown[row.index]
              return (
                <LogRow
                  key={row.key}
                  entry={entry}
                  open={open.has(entry.offset)}
                  onToggle={() => toggle(entry.offset)}
                  index={row.index}
                  measure={virtualizer.measureElement}
                  top={row.start - virtualizer.options.scrollMargin}
                  sources={sources}
                />
              )
            })}
          </div>
        </>
      )}
    </section>
  )
}

function LogRow({
  entry,
  open,
  onToggle,
  index,
  measure,
  top,
  sources,
}: {
  entry: LogEntry
  open: boolean
  onToggle: () => void
  index: number
  measure: (el: HTMLElement | null) => void
  top: number
  sources: boolean
}) {
  const line = (
    <>
      <span className="w-[5.75rem] shrink-0 text-muted-foreground tabular-nums">
        {time.format(new Date(entry.time))}
      </span>
      <span
        className={`w-6 shrink-0 font-semibold ${LEVEL_CLASS[entry.level]}`}
      >
        {LEVEL_CODE[entry.level]}
      </span>
      {sources && (
        <span
          className="hidden w-36 shrink-0 truncate text-muted-foreground md:block"
          title={entry.source ?? undefined}
        >
          {shortSource(entry.source)}
        </span>
      )}
      <span className="min-w-0 flex-1 break-words whitespace-pre-wrap">
        {entry.message}
      </span>
    </>
  )
  return (
    <div
      ref={measure}
      data-index={index}
      className="absolute inset-x-0"
      style={{ transform: `translateY(${top}px)` }}
      data-level={entry.level}
    >
      {entry.detail ? (
        <button
          type="button"
          onClick={onToggle}
          aria-expanded={open}
          className="flex w-full gap-2 px-4 py-px text-left transition-colors hover:bg-muted/50"
        >
          {line}
          <Icon
            icon={ChevronRightIcon}
            className={`mt-0.5 size-3 shrink-0 text-muted-foreground ${open ? "rotate-90" : ""}`}
          />
        </button>
      ) : (
        <div className="flex gap-2 px-4 py-px">{line}</div>
      )}
      {open && entry.detail && (
        <pre className="mx-4 my-1 overflow-x-auto rounded-md bg-muted px-2 py-1 text-[0.625rem] leading-4 whitespace-pre md:ml-[7.25rem]">
          {entry.detail}
        </pre>
      )}
    </div>
  )
}
