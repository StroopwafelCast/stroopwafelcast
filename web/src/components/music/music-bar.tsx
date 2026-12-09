import { useCallback, useEffect, useState } from "react"
import { Link } from "@tanstack/react-router"
import { useSortable } from "@dnd-kit/sortable"
import { CSS } from "@dnd-kit/utilities"
import type { TrackSummary } from "@/api/client"
import { SortableRows } from "@/components/admin/sortable-rows"
import { SleepMenu } from "@/components/audio/sleep-menu"
import { LoudnessMenu } from "@/components/music/loudness-menu"
import { Icon } from "@/components/icon"
import { useUserData } from "@/components/media/use-user-data"
import { ArtistLinks } from "@/components/music/artist-links"
import {
  FindLyricsDialog,
  LyricsBody,
  LyricsPanel,
} from "@/components/music/lyrics"
import { Cover } from "@/components/music/cover"
import { useMusic, useMusicTime } from "@/components/music/music-player"
import { usePlaylists } from "@/components/music/playlists"
import type { QueueEntry } from "@/components/music/queue"
import { SeekBar } from "@/components/player/seek-bar"
import { Button } from "@/components/ui/button"
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover"
import { Slider } from "@/components/ui/slider"
import { Spinner } from "@/components/ui/spinner"
import { formatClock } from "@/lib/format"
import {
  BackIcon,
  CloseIcon,
  DragIcon,
  FavouriteIcon,
  LyricsIcon,
  NextIcon,
  PauseIcon,
  PlayIcon,
  PlaylistIcon,
  PreviousIcon,
  QueueIcon,
  RepeatIcon,
  RepeatOneIcon,
  SearchIcon,
  ShuffleIcon,
  VolumeHighIcon,
  VolumeMuteIcon,
} from "@/lib/icons"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"

/**
 * Music's player bar at the bottom of every page (in the radio bar's place: one plays at a time). Desktop: the song,
 * previous/play/next, the timeline, shuffle, repeat, the heart, the lyrics, the queue, volume, sleep, close. A phone:
 * the song, play/pause and next over a thin progress line; a tap opens Now playing.
 */
export function MusicBar() {
  const music = useMusic()
  const [nowPlaying, setNowPlaying] = useState(false)
  const [lyrics, setLyrics] = useState(false)
  const closeLyrics = useCallback(() => setLyrics(false), [])
  const track = music.current

  useEffect(() => {
    if (!track) return
    const root = document.documentElement
    // Taller on desktop (bigger buttons over the timeline); a phone's has its progress line on top (index.css).
    root.style.setProperty("--player-bar-h", "var(--music-bar-h)")
    return () => {
      root.style.removeProperty("--player-bar-h")
    }
  }, [track])

  if (!track) return null
  return (
    <>
      <div
        className="sticky bottom-0 z-30 border-t bg-background/95 pb-[env(safe-area-inset-bottom)] backdrop-blur supports-[backdrop-filter]:bg-background/80"
        data-testid="music-bar"
        data-tv-edge
        // LB/RB on a controller (TV mode sends them as PageUp/PageDown) skip songs while the bar has the focus.
        onKeyDown={(e) => {
          if (e.key !== "PageUp" && e.key !== "PageDown") return
          e.preventDefault()
          if (e.key === "PageUp") music.previous()
          else music.next()
        }}
      >
        <PhoneProgress />
        <div className="flex h-13 items-center gap-2.5 px-3 md:h-16">
          <button
            type="button"
            className="flex min-w-0 flex-1 items-center gap-2.5 text-left md:hidden"
            aria-label="Open Now playing"
            onClick={() => setNowPlaying(true)}
            data-testid="music-bar-open"
          >
            <Cover
              image={track.cover}
              title={track.albumTitle}
              width={40}
              className="size-10"
            />
            <span className="min-w-0">
              <span
                className="block truncate text-xs font-medium"
                data-testid="music-bar-title"
              >
                {track.title}
              </span>
              <span className="block truncate text-[0.6875rem] text-muted-foreground">
                {track.artists.map((a) => a.name).join(", ")}
              </span>
            </span>
          </button>
          <div className="hidden w-72 min-w-0 shrink-0 items-center gap-2.5 md:flex lg:w-80">
            <Link
              to="/music/albums/$albumId"
              params={{ albumId: track.albumId }}
              className="shrink-0"
              aria-label={track.albumTitle}
            >
              <Cover
                image={track.cover}
                title={track.albumTitle}
                width={40}
                className="size-10"
              />
            </Link>
            <div className="min-w-0">
              <Link
                to="/music/albums/$albumId"
                params={{ albumId: track.albumId }}
                className="block truncate text-xs font-medium hover:underline"
                data-testid="music-bar-title-desktop"
              >
                {track.title}
              </Link>
              <ArtistLinks
                artists={track.artists}
                className="block truncate text-[0.6875rem] text-muted-foreground"
              />
            </div>
            <FavouriteTrack track={track} />
          </div>
          <div className="hidden min-w-0 flex-1 flex-col items-center md:flex">
            <Controls />
            <Timeline />
          </div>
          <div className="flex shrink-0 items-center gap-0.5">
            <PlayPause className="md:hidden" />
            <Button
              variant="ghost"
              size="icon"
              aria-label="Next"
              onClick={music.next}
              className="md:hidden"
            >
              <Icon icon={NextIcon} />
            </Button>
            <Button
              variant="ghost"
              size="icon"
              aria-label="Lyrics"
              title="Lyrics"
              aria-pressed={lyrics}
              onClick={() => setLyrics(!lyrics)}
              className={cn("hidden md:inline-flex", lyrics && "text-primary")}
              data-testid="music-lyrics"
            >
              <Icon icon={LyricsIcon} />
            </Button>
            <QueuePopover />
            {!music.volumeLocked && (
              <div className="hidden w-28 items-center gap-1.5 px-1 lg:flex tv:hidden!">
                <Icon
                  icon={music.volume === 0 ? VolumeMuteIcon : VolumeHighIcon}
                  className="size-3.5 shrink-0 text-muted-foreground"
                />
                <Slider
                  value={[Math.round(music.volume * 100)]}
                  min={0}
                  max={100}
                  aria-label="Volume"
                  onValueChange={(v) =>
                    music.setVolume((Array.isArray(v) ? v[0] : v) / 100)
                  }
                />
              </div>
            )}
            {!music.volumeLocked && (
              <span className="hidden md:inline-flex">
                <LoudnessMenu mode={music.gainMode} onSet={music.setGainMode} />
              </span>
            )}
            <span className="hidden md:inline-flex">
              <SleepMenu
                left={music.sleepLeft}
                endOfSong={music.sleepEndOfSong}
                label="Stop playing after"
                onSet={music.setSleep}
                testId="music-sleep"
              />
            </span>
            <Button
              variant="ghost"
              size="icon"
              aria-label="Stop and clear the queue"
              title="Stop"
              onClick={music.stop}
              className="hidden md:inline-flex"
              data-testid="music-bar-close"
            >
              <Icon icon={CloseIcon} />
            </Button>
          </div>
        </div>
      </div>
      {nowPlaying && <NowPlaying onClose={() => setNowPlaying(false)} />}
      {lyrics && (
        <LyricsPanel onClose={closeLyrics}>
          <FavouriteTrack track={track} />
        </LyricsPanel>
      )}
    </>
  )
}

/** The phone bar's progress: a hairline along its top edge. */
function PhoneProgress() {
  const time = useMusicTime()
  const pct =
    time.duration > 0 ? Math.min(100, (time.position / time.duration) * 100) : 0
  return (
    <div className="h-0.5 bg-muted md:hidden">
      <div className="h-full bg-primary" style={{ width: `${pct}%` }} />
    </div>
  )
}

function PlayPause({
  className,
  size = "icon-lg",
  filled,
}: {
  className?: string
  size?: "icon-lg" | "icon"
  /** The round, filled button between previous and next (a ghost button's dark hover would cover its colour). */
  filled?: boolean
}) {
  const music = useMusic()
  const playing = music.status === "playing"
  return (
    <Button
      variant={filled ? "default" : "ghost"}
      size={size}
      aria-label={playing ? "Pause" : "Play"}
      onClick={music.toggle}
      className={className}
      data-testid="music-toggle"
    >
      {music.status === "loading" ? (
        <Spinner className="size-4" />
      ) : (
        <Icon icon={playing ? PauseIcon : PlayIcon} />
      )}
    </Button>
  )
}

function Controls({ big }: { big?: boolean }) {
  const music = useMusic()
  return (
    <div
      className={cn(
        "flex items-center",
        big ? "w-full justify-between" : "gap-2"
      )}
    >
      <Button
        variant="ghost"
        size="icon"
        aria-label="Shuffle"
        aria-pressed={music.shuffle}
        title="Shuffle"
        onClick={music.toggleShuffle}
        className={cn(music.shuffle ? "text-primary" : "text-muted-foreground")}
        data-testid="music-shuffle"
      >
        <Icon icon={ShuffleIcon} />
      </Button>
      <Button
        variant="ghost"
        size="icon-lg"
        aria-label="Previous"
        onClick={music.previous}
      >
        <Icon icon={PreviousIcon} className={big ? undefined : "size-5"} />
      </Button>
      <PlayPause
        size="icon-lg"
        filled
        className={cn("rounded-full", big ? "size-14" : "size-9")}
      />
      <Button
        variant="ghost"
        size="icon-lg"
        aria-label="Next"
        onClick={music.next}
        data-testid="music-next"
      >
        <Icon icon={NextIcon} className={big ? undefined : "size-5"} />
      </Button>
      <Button
        variant="ghost"
        size="icon"
        aria-label={`Repeat: ${music.repeat === "off" ? "off" : music.repeat === "all" ? "all" : "this song"}`}
        title={
          music.repeat === "off"
            ? "Repeat"
            : music.repeat === "all"
              ? "Repeating all"
              : "Repeating this song"
        }
        onClick={music.cycleRepeat}
        className={cn(
          music.repeat !== "off" ? "text-primary" : "text-muted-foreground"
        )}
        data-testid="music-repeat"
      >
        <Icon icon={music.repeat === "one" ? RepeatOneIcon : RepeatIcon} />
      </Button>
    </div>
  )
}

function Timeline({ className }: { className?: string }) {
  const music = useMusic()
  const time = useMusicTime()
  const [drag, setDrag] = useState<number | null>(null)
  const shown = drag ?? time.position
  return (
    <div
      className={cn(
        "flex w-full max-w-xl items-center gap-2 text-[0.625rem] text-muted-foreground tabular-nums",
        className
      )}
    >
      <span className="w-9 text-right" data-testid="music-position">
        {formatClock(shown)}
      </span>
      <div className="min-w-0 flex-1">
        <SeekBar
          position={time.position}
          duration={time.duration}
          buffered={time.buffered}
          onSeek={music.seek}
          onDrag={setDrag}
        />
      </div>
      <span className="w-9">{formatClock(time.duration)}</span>
    </div>
  )
}

function FavouriteTrack({
  track,
  big,
}: {
  track: TrackSummary
  big?: boolean
}) {
  const userData = useUserData(track.id)
  // The bar's copy of the song is the queue's (not refetched): what was clicked here shows at once.
  const [clicked, setClicked] = useState<{ id: string; on: boolean } | null>(
    null
  )
  const favorite = clicked?.id === track.id ? clicked.on : track.isFavorite
  const setFavorite = (on: boolean) => setClicked({ id: track.id, on })
  return (
    <Button
      variant="ghost"
      size={big ? "icon-lg" : "icon"}
      aria-label={favorite ? "Remove from favourites" : "Add to favourites"}
      aria-pressed={favorite}
      onClick={() => {
        setFavorite(!favorite)
        userData.mutate({ isFavorite: !favorite })
      }}
      className="shrink-0"
    >
      <Icon
        icon={FavouriteIcon}
        className={
          favorite ? "fill-current text-red-500" : "text-muted-foreground"
        }
      />
    </Button>
  )
}

function QueuePopover() {
  return (
    <Popover>
      <PopoverTrigger
        render={
          <Button
            variant="ghost"
            size="icon"
            aria-label="Queue"
            title="Queue"
            className="hidden md:inline-flex"
            data-testid="music-queue"
          />
        }
      >
        <Icon icon={QueueIcon} />
      </PopoverTrigger>
      <PopoverContent side="top" align="end" className="w-96 p-0">
        <QueueList className="max-h-[60svh]" />
      </PopoverContent>
    </Popover>
  )
}

/** Now playing and what's next: a click plays a song, its × takes it out, its handle drags it into place. */
function QueueList({ className }: { className?: string }) {
  const music = useMusic()
  const { entries, index } = music.queue
  const playing = entries[index]
  const next = entries.slice(index + 1)
  const playlists = usePlaylists()
  return (
    <div
      className={cn("overflow-y-auto overscroll-contain py-1", className)}
      data-testid="music-queue-list"
    >
      {entries.length > 1 && (
        <div className="flex justify-end px-2 pb-1">
          <Button
            size="sm"
            variant="ghost"
            onClick={() => playlists.create(entries.map((e) => e.track))}
            data-testid="queue-save"
          >
            <Icon icon={PlaylistIcon} data-icon="inline-start" />
            Save as playlist
          </Button>
        </div>
      )}
      {playing && (
        <>
          <p className="px-3 pt-1.5 pb-1 text-[0.6875rem] font-medium text-muted-foreground">
            Now playing
          </p>
          <QueueRow entry={playing} active />
        </>
      )}
      {next.length > 0 && (
        <>
          <p className="px-3 pt-2.5 pb-1 text-[0.6875rem] font-medium text-muted-foreground">
            Next up
          </p>
          <SortableRows
            ids={next.map((e) => String(e.key))}
            onMove={(id, after) =>
              music.move(
                Number(id),
                after == null ? (playing?.key ?? null) : Number(after)
              )
            }
          >
            {next.map((entry) => (
              <QueueRow key={entry.key} entry={entry} />
            ))}
          </SortableRows>
        </>
      )}
    </div>
  )
}

function QueueRow({
  entry,
  active,
}: {
  entry: QueueEntry<TrackSummary>
  active?: boolean
}) {
  const music = useMusic()
  const {
    attributes,
    listeners,
    setNodeRef,
    setActivatorNodeRef,
    transform,
    transition,
    isDragging,
  } = useSortable({
    id: String(entry.key),
    disabled: active,
    transition: { duration: 100, easing: "ease-out" },
  })
  const track = entry.track
  return (
    <div
      ref={setNodeRef}
      style={{ transform: CSS.Translate.toString(transform), transition }}
      className={cn(
        "group/row flex h-11 items-center gap-2 px-2",
        isDragging && "relative z-10 bg-muted"
      )}
      data-testid="music-queue-row"
    >
      {active ? (
        <span className="w-4" />
      ) : (
        <button
          type="button"
          ref={setActivatorNodeRef}
          {...attributes}
          {...listeners}
          aria-label={`Move ${track.title}`}
          className="cursor-grab touch-none text-muted-foreground"
        >
          <Icon icon={DragIcon} className="size-4" />
        </button>
      )}
      <button
        type="button"
        className="flex min-w-0 flex-1 items-center gap-2 text-left"
        onClick={() => !active && music.jump(entry.key)}
      >
        <Cover
          image={track.cover}
          title={track.albumTitle}
          width={32}
          className="size-8"
        />
        <span className="min-w-0">
          <span
            className={cn(
              "block truncate text-xs",
              active && "font-medium text-primary"
            )}
          >
            {track.title}
          </span>
          <span className="block truncate text-[0.6875rem] text-muted-foreground">
            {track.artists.map((a) => a.name).join(", ")}
          </span>
        </span>
      </button>
      {!active && (
        <Button
          variant="ghost"
          size="icon-sm"
          aria-label={`Remove ${track.title} from the queue`}
          onClick={() => music.remove(entry.key)}
          className="text-muted-foreground"
        >
          <Icon icon={CloseIcon} />
        </Button>
      )}
    </div>
  )
}

/** A phone's full-screen player: big cover (or the lyrics, or the queue), the song, the timeline and the buttons. */
function NowPlaying({ onClose }: { onClose: () => void }) {
  const music = useMusic()
  const me = useMe()
  const [view, setView] = useState<"cover" | "lyrics" | "queue">("cover")
  const [finding, setFinding] = useState(false)
  const track = music.current
  useEffect(() => {
    if (!track) onClose()
  }, [track, onClose])
  if (!track) return null
  const toggle = (to: "lyrics" | "queue") => setView(view === to ? "cover" : to)
  return (
    <div
      className="fixed inset-0 z-50 flex flex-col bg-background pt-[env(safe-area-inset-top)] pb-[max(1rem,env(safe-area-inset-bottom))]"
      role="dialog"
      aria-label="Now playing"
      data-testid="now-playing"
    >
      <div className="flex h-12 shrink-0 items-center gap-2 px-2">
        <Button
          variant="ghost"
          size="icon-lg"
          aria-label="Close"
          onClick={onClose}
        >
          <Icon icon={BackIcon} className="-rotate-90" />
        </Button>
        <p className="min-w-0 flex-1 truncate text-center text-[0.6875rem] font-medium tracking-wide text-muted-foreground uppercase">
          {view === "queue"
            ? "Queue"
            : view === "lyrics"
              ? "Lyrics"
              : track.albumTitle}
        </p>
        {view === "lyrics" && me.isAdmin && (
          <Button
            variant="ghost"
            size="icon-lg"
            aria-label="Find other lyrics"
            onClick={() => setFinding(true)}
          >
            <Icon icon={SearchIcon} />
          </Button>
        )}
        <Button
          variant="ghost"
          size="icon-lg"
          aria-label="Lyrics"
          aria-pressed={view === "lyrics"}
          onClick={() => toggle("lyrics")}
          className={view === "lyrics" ? "text-primary" : undefined}
          data-testid="now-playing-lyrics"
        >
          <Icon icon={LyricsIcon} />
        </Button>
        <Button
          variant="ghost"
          size="icon-lg"
          aria-label="Queue"
          aria-pressed={view === "queue"}
          onClick={() => toggle("queue")}
          className={view === "queue" ? "text-primary" : undefined}
        >
          <Icon icon={QueueIcon} />
        </Button>
      </div>
      {view === "queue" ? (
        <QueueList className="min-h-0 flex-1" />
      ) : view === "lyrics" ? (
        <LyricsBody track={track} />
      ) : (
        <div className="flex min-h-0 flex-1 items-center justify-center px-8">
          <Cover
            image={track.cover}
            title={track.albumTitle}
            width={600}
            className="max-h-full w-full max-w-sm rounded-lg shadow-2xl"
            showTitle
          />
        </div>
      )}
      {finding && (
        <FindLyricsDialog track={track} onDone={() => setFinding(false)} />
      )}
      <div className="mx-auto flex w-full max-w-md shrink-0 flex-col gap-3 px-6 pt-5">
        <div className="flex items-center gap-3">
          <div className="min-w-0 flex-1">
            <p
              className="truncate text-lg font-semibold"
              data-testid="now-playing-title"
            >
              {track.title}
            </p>
            <ArtistLinks
              artists={track.artists}
              onNavigate={onClose}
              className="block truncate text-sm text-muted-foreground"
            />
          </div>
          <FavouriteTrack track={track} big />
        </div>
        <Timeline className="max-w-none" />
        <Controls big />
        <div className="flex justify-between">
          <div className="flex">
            <SleepMenu
              left={music.sleepLeft}
              endOfSong={music.sleepEndOfSong}
              label="Stop playing after"
              onSet={music.setSleep}
            />
            {!music.volumeLocked && (
              <LoudnessMenu mode={music.gainMode} onSet={music.setGainMode} />
            )}
          </div>
          <Button
            variant="ghost"
            size="icon"
            aria-label="Stop and clear the queue"
            onClick={music.stop}
          >
            <Icon icon={CloseIcon} />
          </Button>
        </div>
      </div>
    </div>
  )
}
