import { useMemo } from "react"
import type { ItemSummary } from "@/api/client"
import { Icon } from "@/components/icon"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover"
import { Toggle } from "@/components/ui/toggle"
import { FilterIcon } from "@/lib/icons"

export type Filters = {
  played?: "played" | "unplayed"
  favorites?: boolean
  genres?: string[]
  decades?: number[]
}

export function activeFilters(filters: Filters) {
  return (
    (filters.played ? 1 : 0) +
    (filters.favorites ? 1 : 0) +
    (filters.genres?.length ?? 0) +
    (filters.decades?.length ?? 0)
  )
}

const decadeOf = (year: number) => Math.floor(year / 10) * 10

/**
 * Whether an item passes the filters. A show counts as played when every episode is, and as unplayed while any
 * episode is left. Genres match any of the chosen ones.
 */
export function matchesFilters(item: ItemSummary, filters: Filters) {
  if (filters.played === "played" && !item.played) return false
  if (filters.played === "unplayed") {
    const container = item.unplayedCount != null
    if (container ? item.unplayedCount === 0 : item.played) return false
  }
  if (filters.favorites && !item.isFavorite) return false
  if (
    filters.genres?.length &&
    !item.genres.some((g) => filters.genres!.includes(g))
  )
    return false
  if (
    filters.decades?.length &&
    (item.year == null || !filters.decades.includes(decadeOf(item.year)))
  )
    return false
  return true
}

/** What the filter menu counts genres and decades from (films, shows, albums, songs). */
type FilterItem = { genres?: string[]; year?: number | null }

/** Music: favourites, genres and decades (a song or album has no played state). */
export function matchesMusicFilters(
  item: FilterItem & { isFavorite: boolean },
  filters: Filters
) {
  if (filters.favorites && !item.isFavorite) return false
  if (
    filters.genres?.length &&
    !(item.genres ?? []).some((g) => filters.genres!.includes(g))
  )
    return false
  if (
    filters.decades?.length &&
    (item.year == null || !filters.decades.includes(decadeOf(item.year)))
  )
    return false
  return true
}

/** Played/unplayed/favourites, genres and decades, with counts from the library's own items. */
export function FilterMenu({
  items,
  filters,
  onChange,
  played = true,
}: {
  items: FilterItem[]
  filters: Filters
  onChange: (filters: Filters) => void
  /** Offer Played/Unplayed (not for music). */
  played?: boolean
}) {
  const genres = useMemo(
    () => countBy(items.flatMap((i) => i.genres ?? [])),
    [items]
  )
  const decades = useMemo(
    () =>
      countBy(
        items.filter((i) => i.year != null).map((i) => decadeOf(i.year!))
      ).sort((a, b) => b.value - a.value),
    [items]
  )
  const count = activeFilters(filters)

  const toggle = <T,>(list: T[] | undefined, value: T, on: boolean) => {
    const next = (list ?? []).filter((v) => v !== value)
    if (on) next.push(value)
    return next.length ? next : undefined
  }

  return (
    <Popover>
      <PopoverTrigger
        render={
          <Button
            size="sm"
            variant={count ? "secondary" : "outline"}
            aria-label="Filter"
          />
        }
      >
        <Icon icon={FilterIcon} data-icon="inline-start" />
        <span className="hidden sm:inline">Filter</span>
        {count > 0 && (
          <Badge className="h-4 min-w-4 px-1 tabular-nums">{count}</Badge>
        )}
      </PopoverTrigger>
      <PopoverContent align="end" className="w-64 gap-3 p-0">
        <div className="flex flex-col gap-3 px-2.5 pt-2.5">
          <Section title="Status">
            <div className="flex flex-wrap gap-1">
              {played && (
                <>
                  <Chip
                    pressed={filters.played === "played"}
                    onPressedChange={(on) =>
                      onChange({
                        ...filters,
                        played: on ? "played" : undefined,
                      })
                    }
                  >
                    Played
                  </Chip>
                  <Chip
                    pressed={filters.played === "unplayed"}
                    onPressedChange={(on) =>
                      onChange({
                        ...filters,
                        played: on ? "unplayed" : undefined,
                      })
                    }
                  >
                    Unplayed
                  </Chip>
                </>
              )}
              <Chip
                pressed={!!filters.favorites}
                onPressedChange={(on) =>
                  onChange({ ...filters, favorites: on || undefined })
                }
              >
                Favourites
              </Chip>
            </div>
          </Section>
          {genres.length > 0 && (
            <Section title="Genres">
              <ul className="-mx-1 flex max-h-[220px] flex-col overflow-y-auto">
                {genres.map(({ value, count: n }) => {
                  const id = `genre-${value}`
                  return (
                    <li key={value}>
                      <label
                        htmlFor={id}
                        className="flex h-6 cursor-pointer items-center gap-2 rounded-sm pr-2.5 pl-1 hover:bg-muted"
                      >
                        <Checkbox
                          id={id}
                          checked={filters.genres?.includes(value) ?? false}
                          onCheckedChange={(on) =>
                            onChange({
                              ...filters,
                              genres: toggle(filters.genres, value, on),
                            })
                          }
                        />
                        <span className="truncate">{value}</span>
                        <span className="ml-auto text-muted-foreground tabular-nums">
                          {n}
                        </span>
                      </label>
                    </li>
                  )
                })}
              </ul>
            </Section>
          )}
          {decades.length > 0 && (
            <Section title="Decades">
              <div className="flex flex-wrap gap-1">
                {decades.map(({ value }) => (
                  <Chip
                    key={value}
                    pressed={filters.decades?.includes(value) ?? false}
                    onPressedChange={(on) =>
                      onChange({
                        ...filters,
                        decades: toggle(filters.decades, value, on),
                      })
                    }
                  >
                    {value}s
                  </Chip>
                ))}
              </div>
            </Section>
          )}
        </div>
        <div className="flex justify-end border-t p-1.5">
          <Button
            size="sm"
            variant="ghost"
            disabled={count === 0}
            onClick={() => onChange({})}
          >
            Clear
          </Button>
        </div>
      </PopoverContent>
    </Popover>
  )
}

function Section({
  title,
  children,
}: {
  title: string
  children: React.ReactNode
}) {
  return (
    <section className="flex flex-col gap-1.5">
      <h3 className="text-[0.6875rem] font-medium text-muted-foreground">
        {title}
      </h3>
      {children}
    </section>
  )
}

function Chip(props: React.ComponentProps<typeof Toggle>) {
  return <Toggle size="sm" variant="outline" {...props} />
}

function countBy<T extends string | number>(values: T[]) {
  const counts = new Map<T, number>()
  for (const v of values) counts.set(v, (counts.get(v) ?? 0) + 1)
  return [...counts]
    .map(([value, count]) => ({ value, count }))
    .sort((a, b) => String(a.value).localeCompare(String(b.value)))
}
