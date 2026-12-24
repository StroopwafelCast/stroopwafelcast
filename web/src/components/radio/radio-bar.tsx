import { useEffect } from "react"
import { useQuery } from "@tanstack/react-query"
import { radioStationsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { ChannelLogo } from "@/components/live/channel-logo"
import { FavoriteButton, useFavoriteStation } from "@/components/live/favorites"
import { SignalBars } from "@/components/live/signal-bars"
import { SleepMenu } from "@/components/audio/sleep-menu"
import { BufferMenu } from "@/components/radio/buffer-menu"
import { useRadio } from "@/components/radio/radio-player"
import { Button } from "@/components/ui/button"
import { Slider } from "@/components/ui/slider"
import { Spinner } from "@/components/ui/spinner"
import {
  Back10Icon,
  CloseIcon,
  PauseIcon,
  PlayIcon,
  VolumeHighIcon,
  VolumeMuteIcon,
} from "@/lib/icons"
import { cn } from "@/lib/utils"

/** "−3:20" behind live. */
function behindLabel(seconds: number) {
  const s = Math.round(seconds)
  return `−${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`
}

/**
 * The bar's height (its row and 1px top border) with the home indicator's inset below it, so full-height pages leave
 * room for it (--player-bar-h; without the bar they leave the inset). Without the border every such page scrolled by 1px.
 */
export const BAR_HEIGHT = "calc(3.25rem + 1px + env(safe-area-inset-bottom))"

/**
 * The radio player bar at the bottom of every page (not over the film and TV players): what's on, play/pause,
 * 10 s back, LIVE, volume, close. On a phone: picture, name, now playing, play/pause, close.
 */
export function RadioBar() {
  const radio = useRadio()
  const { station } = radio
  // Whether the station is a favourite, from the list (starring changes it there); not polled from here.
  const stations = useQuery({
    ...radioStationsQuery(),
    enabled: !!station,
    refetchInterval: false,
  })
  const favorite = useFavoriteStation()
  const starred =
    stations.data?.find((s) => s.id === station?.id)?.favorite ??
    station?.favorite ??
    false

  useEffect(() => {
    if (!station) return
    const root = document.documentElement
    root.style.setProperty("--player-bar-h", BAR_HEIGHT)
    return () => {
      root.style.removeProperty("--player-bar-h")
    }
  }, [station])

  if (!station) return null
  const loading = radio.status === "loading"
  const playing = radio.status === "playing"
  const line =
    radio.status === "error"
      ? radio.error
      : loading
        ? "Tuning in…"
        : (radio.nowText ?? station.where)

  return (
    <div
      className="sticky bottom-0 z-30 border-t bg-background/95 pb-[env(safe-area-inset-bottom)] backdrop-blur supports-[backdrop-filter]:bg-background/80"
      data-testid="radio-bar"
      data-tv-edge
    >
      <div className="flex h-13 items-center gap-2.5 px-3">
        {radio.slideUrl ? (
          <img
            src={radio.slideUrl}
            alt=""
            className="aspect-[4/3] h-10 shrink-0 rounded-sm bg-muted object-contain"
          />
        ) : (
          <ChannelLogo channel={station} className="size-10 shrink-0" />
        )}
        <div className="min-w-0 flex-1">
          <div className="flex min-w-0 items-baseline gap-2">
            <span
              className="truncate text-xs font-medium"
              data-testid="radio-bar-station"
            >
              {station.name}
            </span>
            {station.where && (
              <span className="hidden shrink-0 text-[0.625rem] text-muted-foreground sm:inline">
                {station.where}
              </span>
            )}
            {radio.signal && (
              <SignalBars
                level={radio.signal}
                className="self-center text-muted-foreground"
              />
            )}
          </div>
          <div
            className={cn(
              "truncate text-[0.6875rem] text-muted-foreground",
              radio.status === "error" && "text-destructive"
            )}
            data-testid="radio-bar-now"
          >
            {line}
          </div>
        </div>
        <div className="flex shrink-0 items-center gap-0.5">
          {radio.canSeek && (
            <Button
              variant="ghost"
              size="icon"
              className="hidden sm:inline-flex"
              aria-label="Back 10 seconds"
              onClick={() => radio.seekBy(-10)}
            >
              <Icon icon={Back10Icon} />
            </Button>
          )}
          <Button
            variant="ghost"
            size="icon-lg"
            aria-label={playing ? "Pause" : "Play"}
            onClick={radio.toggle}
            data-testid="radio-bar-toggle"
          >
            {loading ? (
              <Spinner className="size-4" />
            ) : (
              <Icon icon={playing ? PauseIcon : PlayIcon} />
            )}
          </Button>
          {radio.canSeek && (
            <Button
              variant="ghost"
              size="sm"
              className={cn(
                "hidden w-14 justify-center tabular-nums sm:inline-flex",
                radio.behind == null && "text-muted-foreground"
              )}
              aria-label="Go to live"
              title={radio.behind == null ? "Live" : "Go to live"}
              onClick={radio.goLive}
              data-testid="radio-bar-live"
            >
              {radio.behind == null ? "LIVE" : behindLabel(radio.behind)}
            </Button>
          )}
          {!radio.volumeLocked && (
            <div className="hidden w-28 items-center gap-1.5 px-1 md:flex tv:hidden!">
              <Icon
                icon={radio.volume === 0 ? VolumeMuteIcon : VolumeHighIcon}
                className="size-3.5 shrink-0 text-muted-foreground"
              />
              <Slider
                value={[Math.round(radio.volume * 100)]}
                min={0}
                max={100}
                aria-label="Volume"
                onValueChange={(v) =>
                  radio.setVolume((Array.isArray(v) ? v[0] : v) / 100)
                }
              />
            </div>
          )}
          <FavoriteButton
            favorite={starred}
            name={station.name}
            onToggle={() =>
              favorite.mutate({ id: station.id, favorite: !starred })
            }
          />
          <SleepMenu
            left={radio.sleepLeft}
            label="Stop the radio after"
            onSet={(sleep) =>
              radio.setSleep(typeof sleep === "number" ? sleep : null)
            }
            testId="radio-sleep"
          />
          {radio.buffer && (
            <BufferMenu buffer={radio.buffer} onSet={radio.setBuffer} />
          )}
          <Button
            variant="ghost"
            size="icon"
            aria-label="Stop the radio"
            onClick={radio.stop}
            data-testid="radio-bar-close"
          >
            <Icon icon={CloseIcon} />
          </Button>
        </div>
      </div>
    </div>
  )
}
