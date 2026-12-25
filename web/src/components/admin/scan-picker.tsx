import type { ReactNode } from "react"
import { SignalBars, type SignalLevel } from "@/components/live/signal-bars"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import { cn } from "@/lib/utils"

export type PickItem = {
  key: string
  name: string
  /** Before its name: a TV channel's. */
  number?: string | null
  /** One for each of the group's columns. */
  cells?: string[]
  /** It's there already, so it can't be ticked. */
  added: boolean
}

export type PickGroup = {
  key: string
  title: ReactNode
  signal?: SignalLevel | null
  /** Headers of the columns after the name. */
  columns?: string[]
  items: PickItem[]
}

const CELL = "w-18 shrink-0 text-right"

/** What a scan found, to tick what to add: nothing is ticked until someone does. */
export function ScanPicker({
  groups,
  picked,
  onChange,
}: {
  groups: PickGroup[]
  picked: ReadonlySet<string>
  onChange: (picked: Set<string>) => void
}) {
  const free = (items: PickItem[]) =>
    items.filter((i) => !i.added).map((i) => i.key)
  const all = free(groups.flatMap((g) => g.items))
  const set = (keys: string[], on: boolean) => {
    const next = new Set(picked)
    for (const key of keys)
      if (on) next.add(key)
      else next.delete(key)
    onChange(next)
  }
  return (
    <div className="flex min-h-0 flex-col gap-2">
      <div className="flex items-center gap-1">
        <Button
          variant="outline"
          size="sm"
          disabled={all.every((k) => picked.has(k))}
          onClick={() => set(all, true)}
        >
          Select all
        </Button>
        <Button
          variant="outline"
          size="sm"
          disabled={!all.some((k) => picked.has(k))}
          onClick={() => set(all, false)}
        >
          Deselect all
        </Button>
      </div>
      <div
        className="max-h-[calc(100dvh-18rem)] overflow-y-auto rounded-md border sm:max-h-96"
        data-testid="scan-picker"
      >
        {groups.map((g) => {
          const keys = free(g.items)
          const full = keys.every((k) => picked.has(k))
          return (
            <section key={g.key} aria-label={g.key}>
              <div className="sticky top-0 z-10 flex h-8 items-center gap-1.5 border-b bg-muted px-2 text-xs font-medium">
                <span className="truncate">{g.title}</span>
                {g.signal && <SignalBars level={g.signal} size="sm" />}
                {groups.length > 1 && keys.length > 0 && (
                  <Button
                    variant="ghost"
                    size="xs"
                    className={cn(!g.columns && "ml-auto")}
                    aria-label={`${full ? "Deselect" : "Select"} all of ${g.key}`}
                    onClick={() => set(keys, !full)}
                  >
                    {full ? "Deselect all" : "Select all"}
                  </Button>
                )}
                <span className="ml-auto flex shrink-0 gap-2 font-normal text-muted-foreground">
                  {g.columns?.map((c) => (
                    <span key={c} className={CELL}>
                      {c}
                    </span>
                  ))}
                </span>
              </div>
              {g.items.map((i) => (
                <label
                  key={i.key}
                  data-testid="scan-item"
                  className={cn(
                    "flex min-h-8 items-center gap-2 border-b px-2 py-1 text-xs last:border-b-0 pointer-coarse:min-h-10",
                    i.added
                      ? "text-muted-foreground"
                      : "cursor-pointer hover:bg-muted/50"
                  )}
                >
                  <Checkbox
                    checked={!i.added && picked.has(i.key)}
                    disabled={i.added}
                    onCheckedChange={(on) => set([i.key], !!on)}
                  />
                  {i.number && (
                    <span className="w-6 shrink-0 text-right text-muted-foreground tabular-nums">
                      {i.number}
                    </span>
                  )}
                  <span className="truncate">{i.name}</span>
                  {i.added && <Badge variant="secondary">Added</Badge>}
                  <span className="ml-auto flex shrink-0 gap-2 text-muted-foreground tabular-nums">
                    {g.columns?.map((c, n) => (
                      <span key={c} className={CELL}>
                        {i.cells?.[n]}
                      </span>
                    ))}
                  </span>
                </label>
              ))}
            </section>
          )
        })}
      </div>
    </div>
  )
}
