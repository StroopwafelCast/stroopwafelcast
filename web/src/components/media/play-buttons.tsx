import { Link } from "@tanstack/react-router"
import type { ItemDetail } from "@/api/client"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { episodeLabel, formatClock, ticksToSeconds } from "@/lib/format"
import { PlayIcon } from "@/lib/icons"

/** Where to start: the resume point in whole seconds, or nothing. */
export function resumeSearch(positionTicks: number | null | undefined) {
  return positionTicks ? { t: Math.floor(ticksToSeconds(positionTicks)) } : {}
}

/**
 * The first actions on an item page: Play, or Resume 12:34 plus From start; for a show, its next episode ("Play
 * S02E03"). Nothing when there's no file to play. The first is where focus starts in TV mode (`data-tv-autofocus`).
 */
export function PlayButtons({ item }: { item: ItemDetail }) {
  if (item.kind === "Series") {
    const next = item.playNext
    if (!next) return null
    return (
      <Button
        size="lg"
        nativeButton={false}
        data-tv-autofocus
        render={
          <Link
            to="/play/$itemId"
            params={{ itemId: next.id }}
            search={resumeSearch(next.positionTicks)}
          />
        }
      >
        <Icon icon={PlayIcon} data-icon="inline-start" />
        {next.positionTicks ? "Resume" : "Play"} {episodeLabel(next)}
      </Button>
    )
  }
  const playable =
    (item.kind === "Movie" ||
      item.kind === "Episode" ||
      item.kind === "Extra" ||
      item.kind === "Recording") &&
    item.files.some((f) => !f.isMissing)
  if (!playable) return null
  // A DVD (the film's default file, the largest): Play opens the disc and its menu, where the disc offers resume.
  const disc = item.files
    .filter((f) => !f.isMissing)
    .sort((a, b) => b.size - a.size)[0]?.disc
  if (disc)
    return (
      <Button
        size="lg"
        nativeButton={false}
        data-tv-autofocus
        render={
          <Link to="/disc/$itemId" params={{ itemId: item.id }} search={{}} />
        }
      >
        <Icon icon={PlayIcon} data-icon="inline-start" />
        Play
      </Button>
    )
  if (item.positionTicks)
    return (
      <>
        <Button
          size="lg"
          nativeButton={false}
          data-tv-autofocus
          render={
            <Link
              to="/play/$itemId"
              params={{ itemId: item.id }}
              search={resumeSearch(item.positionTicks)}
            />
          }
        >
          <Icon icon={PlayIcon} data-icon="inline-start" />
          Resume {formatClock(ticksToSeconds(item.positionTicks))}
        </Button>
        <Button
          size="lg"
          variant="outline"
          nativeButton={false}
          render={
            <Link to="/play/$itemId" params={{ itemId: item.id }} search={{}} />
          }
        >
          From start
        </Button>
      </>
    )
  return (
    <Button
      size="lg"
      nativeButton={false}
      data-tv-autofocus
      render={
        <Link to="/play/$itemId" params={{ itemId: item.id }} search={{}} />
      }
    >
      <Icon icon={PlayIcon} data-icon="inline-start" />
      Play
    </Button>
  )
}
