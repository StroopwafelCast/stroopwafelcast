import { useMemo } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import type { RadioStation } from "@/api/client"
import { radioStationsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { ChannelLogo } from "@/components/live/channel-logo"
import { FavoriteButton, useFavoriteStation } from "@/components/live/favorites"
import { useRadio } from "@/components/radio/radio-player"
import { Badge } from "@/components/ui/badge"
import {
  Empty,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@/components/ui/empty"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { PauseIcon, PlayIcon, RadioIcon } from "@/lib/icons"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"
import { ToolbarGlyph } from "@/components/tv/button-glyph"

type Search = { group?: string }

export const Route = createFileRoute("/_app/radio")({
  validateSearch: (search: Record<string, unknown>): Search => ({
    group: typeof search.group === "string" ? search.group : undefined,
  }),
  loader: ({ context }) => {
    void context.queryClient.prefetchQuery(radioStationsQuery())
  },
  component: RadioPage,
})

function RadioPage() {
  const { group } = Route.useSearch()
  const navigate = useNavigate({ from: Route.fullPath })
  const stations = useQuery(radioStationsQuery())
  const me = useMe()
  const groups = useMemo(
    () =>
      [
        ...new Set(
          (stations.data ?? [])
            .map((s) => s.group)
            .filter((g): g is string => !!g)
        ),
      ].sort((a, b) => a.localeCompare(b)),
    [stations.data]
  )
  const shown = (stations.data ?? []).filter((s) => !group || s.group === group)

  return (
    <div className="flex flex-col">
      <div
        className="flex h-10 shrink-0 items-center gap-3 border-b px-4"
        // TV mode: out of the D-pad's way; a left stick click goes here.
        data-tv-toolbar
      >
        <h1 className="shrink-0 text-sm font-semibold">Radio</h1>
        <ToolbarGlyph />
        {groups.length > 1 && (
          <Select
            value={group ?? "all"}
            onValueChange={(value) =>
              void navigate({
                search: {
                  group: value === "all" ? undefined : (value as string),
                },
                replace: true,
              })
            }
          >
            <SelectTrigger
              size="sm"
              className="ml-auto w-32 sm:w-40"
              aria-label="Group"
            >
              <SelectValue>
                {(v: string) => (v === "all" ? "All groups" : v)}
              </SelectValue>
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="all">All groups</SelectItem>
              {groups.map((g) => (
                <SelectItem key={g} value={g}>
                  {g}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        )}
      </div>

      {stations.isPending ? (
        <div className="grid grid-cols-[repeat(auto-fill,minmax(15rem,1fr))] gap-2 p-4">
          {Array.from({ length: 8 }, (_, i) => (
            <Skeleton key={i} className="h-16" />
          ))}
        </div>
      ) : shown.length === 0 ? (
        <Empty className="min-h-[60svh]">
          <EmptyHeader>
            <EmptyMedia variant="icon">
              <Icon icon={RadioIcon} />
            </EmptyMedia>
            <EmptyTitle>No stations yet</EmptyTitle>
            <EmptyDescription>
              {me.isAdmin ? (
                <>
                  Add a radio tuner or an M3U playlist of internet radio in{" "}
                  <Link
                    to="/admin"
                    search={{ tab: "radio" }}
                    className="underline"
                  >
                    Administration → Radio
                  </Link>
                  .
                </>
              ) : (
                "An administrator can add a radio tuner or a playlist in Administration."
              )}
            </EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : !group && shown.some((s) => s.favorite) ? (
        // Favourites on top; the rest below. Each grid is the list next/previous (lock screen) goes through.
        <>
          <section aria-label="Favourites">
            <h2 className="px-4 pt-4 text-xs font-semibold">Favourites</h2>
            <StationGrid stations={shown.filter((s) => s.favorite)} />
          </section>
          {shown.some((s) => !s.favorite) && (
            <section aria-label="Stations">
              <h2 className="px-4 text-xs font-semibold">Stations</h2>
              <StationGrid stations={shown.filter((s) => !s.favorite)} />
            </section>
          )}
        </>
      ) : (
        <StationGrid stations={shown} />
      )}
    </div>
  )
}

function StationGrid({ stations }: { stations: RadioStation[] }) {
  const radio = useRadio()
  const favorite = useFavoriteStation()
  return (
    <ul
      className="grid grid-cols-[repeat(auto-fill,minmax(15rem,1fr))] gap-2 p-4"
      data-testid="radio-stations"
    >
      {stations.map((station) => {
        const current = radio.station?.id === station.id
        const tuning = current && radio.status === "loading"
        const playing = current && radio.status === "playing"
        return (
          <li key={station.id} className="group/tile relative">
            <button
              type="button"
              onClick={() =>
                current ? radio.toggle() : radio.play(station, stations)
              }
              className={cn(
                "group flex w-full items-center gap-3 rounded-md border p-2 text-left transition-colors hover:bg-muted/60",
                current && "border-primary/60 bg-muted/60"
              )}
              aria-pressed={current}
              data-testid="radio-station"
            >
              <span className="relative shrink-0">
                <ChannelLogo channel={station} className="size-12" />
                {/* Darkened with play/pause on hover and while current; a spinner while it tunes in. */}
                <span
                  className={cn(
                    "absolute inset-0 hidden items-center justify-center rounded-md bg-black/50 text-white group-hover:flex",
                    current && "flex"
                  )}
                >
                  {tuning ? (
                    <Spinner className="size-5" data-testid="radio-tuning" />
                  ) : (
                    <Icon
                      icon={playing ? PauseIcon : PlayIcon}
                      className="size-5"
                    />
                  )}
                </span>
              </span>
              <span className="min-w-0 flex-1">
                <span className="block truncate text-xs font-medium">
                  {station.name}
                </span>
                <span className="block truncate text-[0.6875rem] text-muted-foreground">
                  {(current ? radio.nowText : null) ??
                    station.nowPlaying ??
                    station.group ??
                    station.where}
                </span>
                <span className="mt-1 flex gap-1">
                  {station.source === "Internet" ? (
                    <Badge
                      variant="outline"
                      className="h-4 px-1 text-[0.5625rem]"
                    >
                      Internet
                    </Badge>
                  ) : (
                    station.bands.map((band) => (
                      <Badge
                        key={band}
                        variant="outline"
                        className="h-4 px-1 text-[0.5625rem]"
                      >
                        {band === "Dab" ? "DAB+" : "FM"}
                      </Badge>
                    ))
                  )}
                  {station.weak && (
                    <Badge
                      variant="outline"
                      className="h-4 px-1 text-[0.5625rem] text-muted-foreground"
                      title="DAB+ came in weakly at the last scan"
                    >
                      weak
                    </Badge>
                  )}
                </span>
              </span>
            </button>
            {/* Outside the tile's button (a button can't hold another): shown on hover, on touch screens, or starred. */}
            <FavoriteButton
              size="icon-sm"
              favorite={station.favorite}
              name={station.name}
              onToggle={() =>
                favorite.mutate({
                  id: station.id,
                  favorite: !station.favorite,
                })
              }
              className={cn(
                "absolute top-1 right-1",
                !station.favorite &&
                  "opacity-0 group-hover/tile:opacity-100 focus-visible:opacity-100 pointer-coarse:opacity-100"
              )}
            />
          </li>
        )
      })}
    </ul>
  )
}
