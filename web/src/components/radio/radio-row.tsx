import { useMemo } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link } from "@tanstack/react-router"
import { navigationQuery, radioStationsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { ChannelLogo } from "@/components/live/channel-logo"
import { ScrollRow } from "@/components/media/scroll-row"
import { useRadio } from "@/components/radio/radio-player"
import { Spinner } from "@/components/ui/spinner"
import { PauseIcon, PlayIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"
import { useUiScale } from "@/lib/tv/tv-mode"

/** Width of a station's tile. */
const TILE = 112

/**
 * Home's Radio row: the stations, favourites first, then the order everyone sees. A tile plays its station (or pauses
 * it while it plays); the title opens Radio. Only asked for when there's radio.
 */
export function RadioRow() {
  const navigation = useQuery(navigationQuery())
  const stations = useQuery({
    ...radioStationsQuery(),
    enabled: !!navigation.data?.radio,
  })
  const radio = useRadio()
  const list = useMemo(
    () =>
      [...(stations.data ?? [])].sort(
        (a, b) => Number(b.favorite) - Number(a.favorite)
      ),
    [stations.data]
  )
  const scale = useUiScale()
  if (!navigation.data?.radio || list.length === 0) return null
  return (
    <section className="flex flex-col gap-2" aria-label="Radio">
      <h2 className="text-xs font-semibold">
        <Link to="/radio" className="hover:underline" data-tv-skip>
          Radio
        </Link>
      </h2>
      <ScrollRow label="Radio">
        {list.map((station) => {
          const current = radio.station?.id === station.id
          const tuning = current && radio.status === "loading"
          const playing = current && radio.status === "playing"
          const line =
            (current ? radio.nowText : null) ??
            station.nowPlaying ??
            station.group
          return (
            <li
              key={station.id}
              className="shrink-0"
              style={{ width: TILE * scale }}
              data-testid="home-station"
            >
              <button
                type="button"
                onClick={() =>
                  current ? radio.toggle() : radio.play(station, list)
                }
                aria-pressed={current}
                aria-label={`${playing ? "Pause" : "Play"} ${station.name}`}
                className="group flex w-full flex-col gap-1 rounded-md text-left outline-none focus-visible:ring-2 focus-visible:ring-ring"
              >
                <span className="relative block">
                  <ChannelLogo
                    channel={station}
                    className={cn(
                      "size-28 p-2 ring-1 ring-foreground/5 group-hover:ring-2 group-hover:ring-ring",
                      current && "ring-2 ring-primary/60"
                    )}
                  />
                  {/* Darkened with play/pause on hover and while current; a spinner while it tunes in. */}
                  <span
                    className={cn(
                      "absolute inset-0 hidden items-center justify-center rounded-md bg-black/50 text-white group-hover:flex group-focus-visible:flex tv:group-focus:flex",
                      current && "flex"
                    )}
                  >
                    {tuning ? (
                      <Spinner className="size-6" />
                    ) : (
                      <Icon
                        icon={playing ? PauseIcon : PlayIcon}
                        className="size-6"
                      />
                    )}
                  </span>
                </span>
                <span className="min-w-0 px-0.5">
                  <span className="block truncate text-xs font-medium">
                    {station.name}
                  </span>
                  {line && (
                    <span className="block truncate text-[0.6875rem] text-muted-foreground">
                      {line}
                    </span>
                  )}
                </span>
              </button>
            </li>
          )
        })}
      </ScrollRow>
    </section>
  )
}
