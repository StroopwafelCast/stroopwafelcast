import { useQuery } from "@tanstack/react-query"
import { Link, createFileRoute } from "@tanstack/react-router"
import {
  episodeLabel,
  formatDay,
  formatTimeOfDay,
  programmeEpisode,
} from "@/lib/format"
import { $api, type LiveChannel, type Schemas } from "@/api/client"
import { homeQuery, liveChannelsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { programmeProgress } from "@/components/live/channel-logo"
import { ProgrammeArt, useNow } from "@/components/live/programme-art"
import { RecordingBadge } from "@/components/live/recording-actions"
import { ItemContextMenu } from "@/components/media/item-context-menu"
import { PosterCard, posterState } from "@/components/media/poster-card"
import { resumeSearch } from "@/components/media/play-buttons"
import { ScrollRow } from "@/components/media/scroll-row"
import { AlbumRow } from "@/components/music/album-row"
import { RadioRow } from "@/components/radio/radio-row"
import { ThumbCard } from "@/components/media/thumb-card"
import { Button } from "@/components/ui/button"
import {
  Empty,
  EmptyContent,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@/components/ui/empty"
import { Skeleton } from "@/components/ui/skeleton"
import { MoviesIcon } from "@/lib/icons"
import { useCardScale } from "@/lib/tv/tv-mode"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { useMe } from "@/lib/use-me"

type HomeLibrary = Schemas["HomeLibrary"]
type HomeEntry = Schemas["HomeEntry"]
type LatestItem = Schemas["LatestItem"]

export const Route = createFileRoute("/_app/")({
  loader: ({ context }) => {
    void context.queryClient.prefetchQuery(homeQuery())
    void context.queryClient.prefetchQuery(liveChannelsQuery())
  },
  component: HomePage,
})

/** Width of a poster in the Recently Added rows. */
const CARD = 144
/** Width of a 16:9 card in Continue Watching and Next Up. */
const WIDE = 240

function HomePage() {
  const me = useMe()
  const libraries = $api.useQuery("get", "/api/libraries")
  const home = useQuery(homeQuery())
  const channels = useQuery(liveChannelsQuery())
  // Favourites first, then the order everyone sees.
  const onNow = (channels.data ?? [])
    .filter(
      (c): c is LiveChannel & { now: NonNullable<LiveChannel["now"]> } =>
        c.kind === "Hls" && !!c.now
    )
    .sort((a, b) => Number(b.favorite) - Number(a.favorite))

  if (libraries.isPending) {
    return (
      <div className="flex flex-col gap-2 p-4">
        <Skeleton className="h-5 w-40" />
        <Skeleton className="h-12 w-full max-w-md" />
      </div>
    )
  }

  if (!libraries.data?.length && !onNow.length) {
    return (
      <Empty className="h-full">
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <Icon icon={MoviesIcon} />
          </EmptyMedia>
          <EmptyTitle>No libraries yet</EmptyTitle>
          <EmptyDescription>
            {me.isAdmin
              ? "Add a folder of movies or TV shows to get started."
              : "Ask the server admin to add a library."}
          </EmptyDescription>
        </EmptyHeader>
        {me.isAdmin && (
          <EmptyContent>
            <Button render={<Link to="/admin" />} nativeButton={false}>
              Add a library
            </Button>
          </EmptyContent>
        )}
      </Empty>
    )
  }

  const nothingYet =
    !home.isPending &&
    !onNow.length &&
    !home.data?.continueWatching.length &&
    !home.data?.nextUp.length &&
    !home.data?.libraries.some((h) => h.latest.length > 0)
  if (nothingYet) {
    return (
      <Empty className="h-full" data-testid="home-empty">
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <Icon icon={MoviesIcon} />
          </EmptyMedia>
          <EmptyTitle>Nothing here yet</EmptyTitle>
          <EmptyDescription>
            New movies and episodes show up here once the libraries are scanned.
          </EmptyDescription>
        </EmptyHeader>
      </Empty>
    )
  }

  return (
    <div className="flex flex-col gap-6 p-4 pb-8">
      <h1 className="sr-only">Home</h1>
      {home.isPending ? (
        <LatestSkeleton />
      ) : (
        <>
          {!!home.data?.continueWatching.length && (
            <ThumbRow
              title="Continue watching"
              entries={home.data.continueWatching}
              resume
            />
          )}
          {onNow.length > 0 && <OnNowRow channels={onNow} />}
          {!!home.data?.nextUp.length && (
            <ThumbRow title="Next up" entries={home.data.nextUp} />
          )}
          {!!home.data?.playedRecently.length && (
            <AlbumRow
              title="Played recently"
              albums={home.data.playedRecently}
            />
          )}
          {home.data?.libraries
            .filter((h) => h.latest.length > 0 || h.albums.length > 0)
            .map((h) =>
              h.type === "Music" ? (
                <AlbumRow
                  key={h.libraryId}
                  title={`Recently added in ${h.name}`}
                  albums={h.albums}
                />
              ) : (
                <LatestRow key={h.libraryId} library={h} />
              )
            )}
          <RadioRow />
        </>
      )}
    </div>
  )
}

/** What's on now on the channels with a guide, like Jellyfin's "On Now": a card opens the channel. */
function OnNowRow({
  channels,
}: {
  channels: (LiveChannel & { now: NonNullable<LiveChannel["now"]> })[]
}) {
  const scale = useCardScale()
  const now = useNow()
  return (
    <section className="flex flex-col gap-2" aria-label="On now">
      <h2 className="text-xs font-semibold">
        <Link to="/live-tv" className="hover:underline" data-tv-skip>
          On now
        </Link>
      </h2>
      <ScrollRow label="On now">
        {channels.map((c) => (
          <li
            key={c.id}
            className="shrink-0"
            style={{ width: WIDE * scale }}
            data-testid="on-now"
          >
            <Link
              to="/live/$channelId"
              params={{ channelId: c.id }}
              className="group/thumb flex flex-col gap-1 rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <div className="relative">
                <ProgrammeArt
                  programme={c.now}
                  channel={c}
                  width={WIDE * scale}
                  progress={programmeProgress(c.now, now)}
                  badge
                  className="ring-1 ring-foreground/5 group-hover/thumb:ring-2 group-hover/thumb:ring-ring"
                />
                {c.recording && (
                  <RecordingBadge className="absolute top-2 right-2" />
                )}
              </div>
              <div className="min-w-0 px-0.5">
                <p className="truncate text-xs font-medium" title={c.now.title}>
                  {c.now.title}
                </p>
                {programmeEpisode(c.now) && (
                  <p
                    className="truncate text-[0.6875rem] text-muted-foreground"
                    title={programmeEpisode(c.now)}
                  >
                    {programmeEpisode(c.now)}
                  </p>
                )}
                <p className="truncate text-[0.6875rem] text-muted-foreground tabular-nums">
                  {c.name} · {formatTimeOfDay(c.now.start)} –{" "}
                  {formatTimeOfDay(c.now.end)}
                </p>
              </div>
            </Link>
          </li>
        ))}
      </ScrollRow>
    </section>
  )
}

function LatestRow({ library }: { library: HomeLibrary }) {
  const scale = useCardScale()
  return (
    <section
      className="flex flex-col gap-2"
      aria-label={`Recently added in ${library.name}`}
    >
      <h2 className="text-xs font-semibold">
        <Link
          to="/libraries/$libraryId"
          params={{ libraryId: library.libraryId }}
          search={{ sort: "dateAdded" }}
          className="hover:underline"
          data-tv-skip
        >
          Recently added in {library.name}
        </Link>
      </h2>
      <ScrollRow label={`Recently added in ${library.name}`}>
        {library.latest.map((l) => (
          <li
            key={l.item.id}
            className="shrink-0"
            style={{ width: CARD * scale }}
          >
            <ItemContextMenu item={l.item}>
              <Link
                to="/items/$itemId"
                params={{ itemId: l.item.id }}
                className="block rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
              >
                <PosterCard
                  title={l.item.title}
                  subtitle={subtitle(l)}
                  imageUrl={
                    l.item.primary
                      ? imageUrl(l.item.primary, CARD * scale)
                      : undefined
                  }
                  imageSrcSet={
                    l.item.primary
                      ? imageSrcSet(l.item.primary, CARD * scale)
                      : undefined
                  }
                  {...posterState(l.item)}
                />
              </Link>
            </ItemContextMenu>
          </li>
        ))}
      </ScrollRow>
    </section>
  )
}

function subtitle({ item, newEpisodes, episode }: LatestItem) {
  if (item.kind !== "Series") return item.year ? String(item.year) : undefined
  if (newEpisodes > 1) return `${newEpisodes} new episodes`
  return episode ? `${episodeLabel(episode)} · ${episode.title}` : undefined
}

function LatestSkeleton() {
  const scale = useCardScale()
  return (
    <div className="flex flex-col gap-2">
      <Skeleton className="h-3 w-40" />
      <div className="flex gap-3 overflow-hidden">
        {Array.from({ length: 8 }, (_, i) => (
          <Skeleton
            key={i}
            className="aspect-2/3 shrink-0"
            style={{ width: CARD * scale }}
          />
        ))}
      </div>
    </div>
  )
}

/**
 * Continue Watching (opens the player where you left off) or Next Up (opens the episode): 16:9 cards with the
 * episode still, else the backdrop.
 */
function ThumbRow({
  title,
  entries,
  resume,
}: {
  title: string
  entries: HomeEntry[]
  resume?: boolean
}) {
  const scale = useCardScale()
  return (
    <section className="flex flex-col gap-2" aria-label={title}>
      <h2 className="text-xs font-semibold">{title}</h2>
      <ScrollRow label={title}>
        {entries.map(({ item, thumb }) => {
          const episode = item.kind === "Episode"
          const card = (
            <ThumbCard
              title={episode ? (item.seriesTitle ?? item.title) : item.title}
              subtitle={
                episode
                  ? `${episodeLabel(item)} · ${item.title}`
                  : item.kind === "Recording"
                    ? formatDay(item.premiereDate) || undefined
                    : item.year
                      ? String(item.year)
                      : undefined
              }
              imageUrl={thumb ? imageUrl(thumb, WIDE * scale) : undefined}
              imageSrcSet={thumb ? imageSrcSet(thumb, WIDE * scale) : undefined}
              progress={item.progress ?? undefined}
            />
          )
          const className =
            "block rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
          return (
            <li
              key={item.id}
              className="shrink-0"
              style={{ width: WIDE * scale }}
            >
              <ItemContextMenu item={item}>
                {resume ? (
                  <Link
                    to="/play/$itemId"
                    params={{ itemId: item.id }}
                    search={resumeSearch(item.positionTicks)}
                    className={className}
                  >
                    {card}
                  </Link>
                ) : (
                  <Link
                    to="/items/$itemId"
                    params={{ itemId: item.id }}
                    className={className}
                  >
                    {card}
                  </Link>
                )}
              </ItemContextMenu>
            </li>
          )
        })}
      </ScrollRow>
    </section>
  )
}
