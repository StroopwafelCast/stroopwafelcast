import { Fragment, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import {
  $api,
  type Credit,
  type ImageRef,
  type ItemDetail,
  type ItemSummary,
  type Schemas,
} from "@/api/client"
import { collectionQuery, itemQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { EpisodeOrderSubmenu } from "@/components/metadata/episode-order-menu"
import { CollectionsDialog } from "@/components/collections/collections"
import { AgeRatingDialog } from "@/components/metadata/age-rating-dialog"
import { IdentifyDialog } from "@/components/metadata/identify-dialog"
import { useRefreshItem } from "@/components/metadata/use-refresh-item"
import { EpisodeRow } from "@/components/media/episode-row"
import { ItemContextMenu } from "@/components/media/item-context-menu"
import { markablePlayed, partlyWatched } from "@/components/media/played-state"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { PlayabilityBadge } from "@/components/media/playability-badge"
import { PosterCard, posterState } from "@/components/media/poster-card"
import { PlayButtons, resumeSearch } from "@/components/media/play-buttons"
import { ScrollRow } from "@/components/media/scroll-row"
import { useFetches } from "@/components/media/use-fetches"
import { useUserData } from "@/components/media/use-user-data"
import { useDeleteRecording } from "@/components/live/recording-actions"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import {
  FavoriteButton,
  PlayedButton,
} from "@/components/media/user-data-buttons"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import {
  episodeLabel,
  formatClock,
  formatDay,
  formatRuntime,
  formatWhen,
  runtimeMinutes,
} from "@/lib/format"
import {
  BackIcon,
  CheckCircleIcon,
  CollectionIcon,
  DeleteIcon,
  MoreIcon,
  PlayIcon,
  RefreshIcon,
  SearchIcon,
  StarIcon,
  UnplayedIcon,
  UserIcon,
} from "@/lib/icons"
import { imageSrcSet, imageUrl } from "@/lib/images"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"

export const Route = createFileRoute("/_app/items/$itemId")({
  // The open season tab, so Back from an episode returns to it.
  validateSearch: (search: Record<string, unknown>): { season?: number } => ({
    season: typeof search.season === "number" ? search.season : undefined,
  }),
  loader: ({ context, params }) => {
    void context.queryClient.prefetchQuery(itemQuery(params.itemId))
  },
  component: ItemPage,
})

const SOURCE: Record<ItemDetail["metadataSource"], string> = {
  None: "From file names",
  Nfo: "From NFO",
  Tmdb: "From TMDB",
  Manual: "Edited",
}

function ItemPage() {
  const { itemId } = Route.useParams()
  const item = useQuery(itemQuery(itemId))

  if (item.isPending)
    return (
      <div className="flex flex-col gap-4 p-4">
        <Skeleton className="h-40 w-full" />
        <Skeleton className="h-4 w-1/3" />
      </div>
    )
  if (!item.data)
    return <p className="p-4 text-xs text-muted-foreground">Not found.</p>
  const data = item.data

  return (
    // isolate: the backdrop sits behind this page's content, above the main area's own background.
    <div className="relative isolate flex flex-col pb-8">
      {data.backdrop && <PageBackdrop image={data.backdrop} />}
      <Hero item={data} />
      {data.cast.length > 0 && <Cast cast={data.cast} />}
      {data.collections.map((c) => (
        <CollectionRow key={c.id} collection={c} itemId={data.id} />
      ))}
      {data.kind === "Series" && <Seasons item={data} />}
      <ItemExtras item={data} />
    </div>
  )
}

/**
 * From lg (1024 px) up, the item's backdrop is behind the whole page (the user's call, 2026-11-13: a banner on top showed only
 * a thin band of it on a wide screen): fixed to the window, so it stays put while the page scrolls, and dimmed, darker
 * towards the bottom where the rows are, so everything on it stays readable. The top bar blurs it. Narrower pages keep
 * the banner (in `Hero`).
 */
function PageBackdrop({ image }: { image: ImageRef }) {
  return (
    <div
      data-testid="item-backdrop"
      aria-hidden
      className="pointer-events-none fixed inset-0 -z-10 hidden bg-background lg:block"
    >
      <img
        src={imageUrl(image, 1280)}
        srcSet={imageSrcSet(image, 1280)}
        alt=""
        className="size-full object-cover opacity-25"
      />
      <div className="absolute inset-0 bg-linear-to-b from-background/10 via-background/50 to-background/90" />
    </div>
  )
}

const CREW: Partial<Record<Credit["kind"], string>> = {
  Director: "Directed by",
  Writer: "Written by",
  Creator: "Created by",
}

function Hero({ item }: { item: ItemDetail }) {
  const me = useMe()
  const [identifying, setIdentifying] = useState(false)
  const [collecting, setCollecting] = useState(false)
  const [rating, setRating] = useState(false)
  const [deleting, setDeleting] = useState(false)
  const refresh = useRefreshItem(item.id)
  const recording = item.recording
  const deletable = !!recording && (recording.createdByMe || me.isAdmin)
  const userData = useUserData(item.id)
  const identifiable = item.kind === "Movie" || item.kind === "Series"
  const crew = (["Director", "Writer", "Creator"] as const)
    .map((kind) => ({
      label: CREW[kind]!,
      people: [
        ...new Map(
          item.crew
            .filter((c) => c.kind === kind)
            .map((c) => [c.personId, c.name])
        ),
      ],
    }))
    .filter((c) => c.people.length > 0)
  const playable = item.kind !== "Extra"
  const favourable =
    item.kind === "Movie" || item.kind === "Series" || item.kind === "Episode"
  /** An admin's actions (Identify, Refresh, Collections, Episode order) are for films and shows. */
  const admin = me.isAdmin && identifiable
  // Identify, Refresh and the episode order ask TMDB: not for a library that doesn't fetch from the internet.
  const fetches = useFetches(item.libraryId)
  const meta = recording
    ? [
        [
          item.seasonNumber != null || item.episodeNumber != null
            ? episodeLabel(item)
            : null,
          recording.subTitle,
        ]
          .filter(Boolean)
          .join(" · "),
        formatWhen(recording.airedAt),
        recording.channelName,
        formatRuntime(item.runtimeTicks),
      ].filter(Boolean)
    : [
        item.kind === "Episode" ? episodeLabel(item) : null,
        item.year,
        formatRuntime(item.runtimeTicks),
        // The age badge says the same as a rating that is only a number.
        item.chosenAge != null || item.officialRating === String(item.minAge)
          ? null
          : item.officialRating,
      ].filter(Boolean)
  const age =
    item.minAge != null
      ? item.minAge === 0
        ? "All ages"
        : `${item.minAge}+`
      : admin
        ? "No age rating"
        : null
  const wide = item.kind === "Episode" || item.kind === "Recording"

  return (
    <div className="relative">
      {/* Below lg: a banner of the backdrop, faded at the bottom, under the art (from lg up it's the page's background). */}
      {item.backdrop && (
        <div
          data-testid="item-banner"
          className="absolute inset-x-0 top-0 h-56 overflow-hidden bg-muted lg:hidden"
        >
          <img
            src={imageUrl(item.backdrop, 1280)}
            srcSet={imageSrcSet(item.backdrop, 1280)}
            alt=""
            className="size-full object-cover opacity-60"
          />
          <div className="absolute inset-0 bg-linear-to-t from-background via-background/70 to-transparent" />
        </div>
      )}
      <div
        className={cn(
          // Phones stack the art above the text (a narrow text column beside it read badly); from sm side by side.
          // items-start: a stretched row would override the art's aspect ratio.
          "relative flex flex-col gap-4 px-4 sm:flex-row sm:items-start lg:pt-8",
          // Below lg the art overlaps the banner's lower part; from lg up there's no banner to clear.
          item.backdrop ? "pt-24" : "pt-4"
        )}
      >
        <div
          data-testid="item-art"
          className={
            wide
              ? "aspect-video w-full shrink-0 overflow-hidden rounded-md bg-muted shadow-lg ring-1 ring-foreground/10 sm:w-72"
              : "aspect-2/3 w-32 shrink-0 overflow-hidden rounded-md bg-muted shadow-lg ring-1 ring-foreground/10 sm:w-48"
          }
        >
          {item.primary ? (
            <img
              src={imageUrl(item.primary, wide ? 288 : 192)}
              srcSet={imageSrcSet(item.primary, wide ? 288 : 192)}
              alt=""
              className="size-full object-cover"
            />
          ) : (
            <PlaceholderArt title={item.title} />
          )}
        </div>
        <div
          className={cn(
            "flex min-w-0 flex-1 flex-col gap-1.5",
            // Beside the art over a banner, the title starts a little lower.
            item.backdrop ? "sm:pt-8 lg:pt-1" : "sm:pt-1"
          )}
        >
          {item.seriesId && item.seriesTitle && (
            <Link
              to="/items/$itemId"
              params={{ itemId: item.seriesId }}
              className="flex w-fit items-center gap-1 text-xs text-muted-foreground hover:text-foreground"
            >
              <Icon icon={BackIcon} className="size-3" />
              {item.seriesTitle}
            </Link>
          )}
          {recording && (
            <Link
              to="/live-tv"
              search={{ view: "recordings" }}
              className="flex w-fit items-center gap-1 text-xs text-muted-foreground hover:text-foreground"
            >
              <Icon icon={BackIcon} className="size-3" />
              Recordings
            </Link>
          )}
          <h1 className="text-xl font-semibold tracking-tight">{item.title}</h1>
          <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
            {meta.map((m, i) => (
              <span key={i}>{m}</span>
            ))}
            {age && (
              <Badge
                variant="outline"
                title="Age rating"
                data-testid="item-age"
              >
                {age}
              </Badge>
            )}
            {item.communityRating != null && (
              <span className="inline-flex items-center gap-1 tabular-nums">
                <Icon icon={StarIcon} className="size-3 text-amber-400" />
                {item.communityRating.toFixed(1)}
              </span>
            )}
            {item.originalTitle && item.originalTitle !== item.title && (
              <span className="italic">{item.originalTitle}</span>
            )}
            <PlayIssue item={item} />
          </div>
          {item.genres.length > 0 && recording && (
            <div className="flex flex-wrap gap-1">
              {item.genres.map((g) => (
                <Badge key={g} variant="secondary">
                  {g}
                </Badge>
              ))}
            </div>
          )}
          {item.genres.length > 0 && !recording && (
            <div className="flex flex-wrap gap-1">
              {item.genres.map((g) => (
                <Badge
                  key={g}
                  variant="secondary"
                  render={
                    <Link
                      to="/libraries/$libraryId"
                      params={{ libraryId: item.libraryId }}
                      search={{ genres: [g] }}
                    />
                  }
                  className="transition-colors hover:bg-secondary/70"
                  title={`More ${g}`}
                >
                  {g}
                </Badge>
              ))}
            </div>
          )}
          {item.tagline && (
            <p className="text-xs text-muted-foreground italic">
              {item.tagline}
            </p>
          )}
          {item.overview && (
            <p className="max-w-3xl text-xs/relaxed">{item.overview}</p>
          )}
          {crew.length > 0 && (
            <p className="text-[0.6875rem] text-muted-foreground">
              {crew.map((c, i) => (
                <span key={c.label}>
                  {i > 0 && " · "}
                  {c.label}{" "}
                  {c.people.map(([id, name], j) => (
                    <Fragment key={id}>
                      {j > 0 && ", "}
                      <Link
                        to="/people/$personId"
                        params={{ personId: id }}
                        className="text-foreground hover:underline"
                      >
                        {name}
                      </Link>
                    </Fragment>
                  ))}
                </span>
              ))}
            </p>
          )}
          {recording?.problem && (
            <p className="text-[0.6875rem] text-amber-600 dark:text-amber-400">
              {recording.problem}
            </p>
          )}
          <div
            className={cn(
              "flex flex-wrap items-center gap-x-3 gap-y-1 text-[0.6875rem] text-muted-foreground",
              recording && "hidden"
            )}
          >
            <span>{SOURCE[item.metadataSource]}</span>
            {item.imdbId && (
              <span className="font-mono">IMDb {item.imdbId}</span>
            )}
            {item.tmdbId != null && (
              <span className="font-mono">TMDB {item.tmdbId}</span>
            )}
            {item.tvdbId != null && (
              <span className="font-mono">TVDB {item.tvdbId}</span>
            )}
            {identifiable && !item.metadataRefreshedAt && (
              <span className="text-amber-600 dark:text-amber-400">
                Not matched on TMDB
              </span>
            )}
          </div>
          <div className="mt-1 flex flex-wrap items-center gap-1.5">
            <PlayButtons item={item} />
            {favourable && <FavoriteButton item={item} />}
            {(playable || admin) && (
              <>
                {/* Play and the favourite are in sight; played and the admin's actions are in the ⋯ menu. */}
                <DropdownMenu>
                  <DropdownMenuTrigger
                    render={
                      <Button
                        size="icon-lg"
                        variant="outline"
                        aria-label="More actions"
                        title="More actions"
                      />
                    }
                  >
                    {refresh.isPending ? <Spinner /> : <Icon icon={MoreIcon} />}
                  </DropdownMenuTrigger>
                  <DropdownMenuContent align="start" className="w-48">
                    {playable && markablePlayed(item) && (
                      <DropdownMenuItem
                        onClick={() => userData.mutate({ played: true })}
                      >
                        <Icon icon={CheckCircleIcon} />
                        Mark played
                      </DropdownMenuItem>
                    )}
                    {playable && (item.played || partlyWatched(item)) && (
                      <DropdownMenuItem
                        onClick={() => userData.mutate({ played: false })}
                      >
                        <Icon icon={UnplayedIcon} />
                        Mark unplayed
                      </DropdownMenuItem>
                    )}
                    {deletable && (
                      <>
                        <DropdownMenuSeparator />
                        <DropdownMenuItem
                          variant="destructive"
                          onClick={() => setDeleting(true)}
                        >
                          <Icon icon={DeleteIcon} />
                          Delete recording
                        </DropdownMenuItem>
                      </>
                    )}
                    {playable && admin && <DropdownMenuSeparator />}
                    {admin && (
                      <>
                        {fetches && (
                          <>
                            <DropdownMenuItem
                              onClick={() => setIdentifying(true)}
                            >
                              <Icon icon={SearchIcon} />
                              Identify…
                            </DropdownMenuItem>
                            <DropdownMenuItem
                              disabled={refresh.isPending}
                              onClick={() => refresh.mutate()}
                            >
                              <Icon icon={RefreshIcon} />
                              Refresh metadata
                            </DropdownMenuItem>
                          </>
                        )}
                        {(item.kind === "Movie" || item.kind === "Series") && (
                          <DropdownMenuItem onClick={() => setRating(true)}>
                            <Icon icon={UserIcon} />
                            Age rating…
                          </DropdownMenuItem>
                        )}
                        {item.kind === "Movie" && (
                          <DropdownMenuItem onClick={() => setCollecting(true)}>
                            <Icon icon={CollectionIcon} />
                            Collections…
                          </DropdownMenuItem>
                        )}
                        {item.kind === "Series" &&
                          item.tmdbId != null &&
                          fetches && (
                            <EpisodeOrderSubmenu
                              seriesId={item.id}
                              current={item.tmdbEpisodeGroupId}
                            />
                          )}
                      </>
                    )}
                  </DropdownMenuContent>
                </DropdownMenu>
              </>
            )}
            {admin && item.kind === "Movie" && (
              <CollectionsDialog
                item={item}
                open={collecting}
                onOpenChange={setCollecting}
              />
            )}
            {admin && (
              <AgeRatingDialog
                item={item}
                open={rating}
                onOpenChange={setRating}
              />
            )}
            {admin && (
              <IdentifyDialog
                itemId={item.id}
                open={identifying}
                onOpenChange={setIdentifying}
              />
            )}
            {recording && (
              <DeleteRecordingDialog
                recordingId={recording.id}
                title={item.title}
                open={deleting}
                onOpenChange={setDeleting}
              />
            )}
          </div>
        </div>
      </div>
    </div>
  )
}

/** Deleting a recording from its page: the file and the item go, and the page goes back to Recordings. */
function DeleteRecordingDialog({
  recordingId,
  title,
  open,
  onOpenChange,
}: {
  recordingId: string
  title: string
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  const navigate = useNavigate()
  const remove = useDeleteRecording()
  return (
    <AlertDialog open={open} onOpenChange={onOpenChange}>
      <AlertDialogContent size="sm">
        <AlertDialogHeader>
          <AlertDialogTitle>Delete {title}?</AlertDialogTitle>
          <AlertDialogDescription>
            The recording and its file are deleted for everyone.
          </AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Cancel</AlertDialogCancel>
          <AlertDialogAction
            variant="destructive"
            disabled={remove.isPending}
            onClick={() =>
              remove.mutate(recordingId, {
                onSuccess: () =>
                  void navigate({
                    to: "/live-tv",
                    search: { view: "recordings" },
                    replace: true,
                  }),
              })
            }
          >
            {remove.isPending && <Spinner data-icon="inline-start" />}
            Delete
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  )
}

function Seasons({ item }: { item: ItemDetail }) {
  const { season } = Route.useSearch()
  const navigate = useNavigate({ from: Route.fullPath })
  if (item.seasons.length === 0) return null
  const selected =
    item.seasons.find((s) => s.number === season) ?? item.seasons[0]
  return (
    <section className="mt-6 px-4">
      <Tabs
        value={selected.id}
        onValueChange={(id) => {
          const next = item.seasons.find((s) => s.id === id)
          if (!next) return
          // Replace, so Back leaves the show instead of walking through tabs; and keep the scroll position.
          void navigate({
            search: (prev) => ({ ...prev, season: next.number }),
            replace: true,
            resetScroll: false,
          })
        }}
      >
        <TabsList variant="line" className="h-8 flex-wrap">
          {item.seasons.map((s) => (
            <TabsTrigger key={s.id} value={s.id}>
              {s.title}
            </TabsTrigger>
          ))}
        </TabsList>
        {item.seasons.map((s) => (
          <TabsContent key={s.id} value={s.id} className="mt-2 flex flex-col">
            <div className="mb-1 flex items-center gap-2 text-[0.6875rem] text-muted-foreground tabular-nums">
              <span>
                {s.episodes.length} episode{s.episodes.length === 1 ? "" : "s"}
              </span>
              {s.episodes.length > 0 && <SeasonPlayed season={s} />}
            </div>
            {s.overview && (
              <p className="mb-2 max-w-3xl text-xs/relaxed text-muted-foreground">
                {s.overview}
              </p>
            )}
            {s.episodes.map((e) => (
              // The link covers the row and the played toggle sits on top, so no button is nested in a link.
              <ItemContextMenu key={e.id} item={e}>
                <div className="group/episode relative">
                  <EpisodeRow
                    number={episodeLabel(e)}
                    title={e.title}
                    overview={e.overview ?? undefined}
                    runtimeMinutes={runtimeMinutes(e.runtimeTicks)}
                    airDate={formatDay(e.premiereDate) || undefined}
                    stillUrl={e.primary ? imageUrl(e.primary, 144) : undefined}
                    stillSrcSet={
                      e.primary ? imageSrcSet(e.primary, 144) : undefined
                    }
                    className={e.isMissing ? "opacity-50" : undefined}
                    progress={e.progress ?? undefined}
                    end={<PlayedButton item={e} compact />}
                    play={
                      e.isMissing ? undefined : (
                        <Link
                          to="/play/$itemId"
                          params={{ itemId: e.id }}
                          search={resumeSearch(e.positionTicks)}
                          aria-label={`Play ${episodeLabel(e)}`}
                          className="absolute inset-0 flex items-center justify-center bg-black/40 opacity-0 outline-none group-hover/episode:opacity-100 focus-visible:opacity-100"
                        >
                          <Icon icon={PlayIcon} className="size-6 text-white" />
                        </Link>
                      )
                    }
                  />
                  <Link
                    to="/items/$itemId"
                    params={{ itemId: e.id }}
                    aria-label={`${episodeLabel(e)} ${e.title}`}
                    className="absolute inset-0 z-[1] rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
                  />
                </div>
              </ItemContextMenu>
            ))}
            {s.extras.length > 0 && <Extras extras={s.extras} inline />}
          </TabsContent>
        ))}
      </Tabs>
    </section>
  )
}

/** The other films of the movie's collection, by release; the title opens the collection. */
function CollectionRow({
  collection,
  itemId,
}: {
  collection: ItemDetail["collections"][number]
  itemId: string
}) {
  const films = useQuery(collectionQuery(collection.id))
  const others = (films.data?.items ?? []).filter((i) => i.id !== itemId)
  const title = `Part of ${collection.name}`
  return (
    <section className="mt-6 flex flex-col gap-2 px-4" aria-label={title}>
      <h2 className="text-xs font-semibold">
        <Link
          to="/collections/$collectionId"
          params={{ collectionId: collection.id }}
          className="hover:underline"
        >
          {title}
        </Link>
      </h2>
      {films.isPending ? (
        <Skeleton className="aspect-2/3 w-28" />
      ) : others.length === 0 ? (
        <p className="text-xs text-muted-foreground">
          No other movies in it yet.
        </p>
      ) : (
        <ScrollRow label={title}>
          {others.map((item) => (
            <li key={item.id} className="w-28 shrink-0">
              <ItemContextMenu item={item}>
                <Link
                  to="/items/$itemId"
                  params={{ itemId: item.id }}
                  className="block rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
                >
                  <PosterCard
                    title={item.title}
                    subtitle={item.year ? String(item.year) : undefined}
                    imageUrl={
                      item.primary ? imageUrl(item.primary, 112) : undefined
                    }
                    imageSrcSet={
                      item.primary ? imageSrcSet(item.primary, 112) : undefined
                    }
                    {...posterState(item)}
                  />
                </Link>
              </ItemContextMenu>
            </li>
          ))}
        </ScrollRow>
      )}
    </section>
  )
}

/** A horizontally scrolling row of cast photos, names and characters. */
function Cast({ cast }: { cast: Credit[] }) {
  return (
    <section className="mt-6 flex flex-col gap-2 px-4">
      <h2 className="text-xs font-semibold">Cast</h2>
      <ScrollRow label="Cast">
        {cast.map((c) => (
          <li key={c.personId} className="w-20 shrink-0 sm:w-24">
            <Link
              to="/people/$personId"
              params={{ personId: c.personId }}
              className="group/person flex flex-col gap-1 rounded-md outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              <span className="aspect-2/3 w-full overflow-hidden rounded-md bg-muted ring-1 ring-foreground/5 group-hover/person:ring-2 group-hover/person:ring-ring">
                {c.image ? (
                  <img
                    src={imageUrl(c.image, 96)}
                    srcSet={imageSrcSet(c.image, 96)}
                    alt=""
                    loading="lazy"
                    className="size-full object-cover"
                  />
                ) : (
                  <PlaceholderArt title={c.name} showTitle={false} />
                )}
              </span>
              <span className="line-clamp-2 text-xs leading-tight font-medium">
                {c.name}
              </span>
              {c.role && (
                <span className="line-clamp-2 text-[0.6875rem] leading-tight text-muted-foreground">
                  {c.role}
                </span>
              )}
            </Link>
          </li>
        ))}
      </ScrollRow>
    </section>
  )
}

/**
 * Only when there's something to know: converted audio, can't play here, missing, unreadable. A file that plays
 * directly (or isn't probed yet) shows nothing; no news is good news.
 */
function PlayIssue({ item }: { item: ItemDetail }) {
  if (item.files.length === 0) return null
  const present = item.files.filter((f) => !f.isMissing)
  if (present.length === 0) return <Badge variant="destructive">Missing</Badge>
  if (present.some((f) => f.playability === "DirectPlay")) return null
  const f = present[0]
  if (f.probeError)
    return (
      <span className="text-destructive" title={f.probeError}>
        Can't be read
      </span>
    )
  if (f.playability === "Unknown") return null
  // Recordings are MPEG-TS by design: repackaging them while playing is cheap and nothing to report.
  if (item.kind === "Recording" && f.playability === "ContainerUnsupported")
    return null
  return <PlayabilityBadge value={f.playability} />
}

const EXTRA_TYPES: Record<NonNullable<ItemSummary["extraType"]>, string> = {
  Trailer: "Trailer",
  Featurette: "Featurette",
  BehindTheScenes: "Behind the scenes",
  DeletedScene: "Deleted scene",
  Interview: "Interview",
  Scene: "Scene",
  Short: "Short",
  Sample: "Sample",
  Clip: "Clip",
  Other: "Extra",
}

/** The item's extras: its extras' files, and for a film on a disc the disc's other videos (asked for once it shows). */
function ItemExtras({ item }: { item: ItemDetail }) {
  const disc = item.files.find(
    (f) => (f.disc || f.container === "bluray") && !f.isMissing
  )
  const titles = $api.useQuery(
    "get",
    "/api/discs/{fileId}/extras",
    { params: { path: { fileId: disc?.id ?? "" } } },
    { enabled: !!disc, staleTime: Infinity }
  )
  const onDisc = disc ? (titles.data ?? []) : []
  if (item.extras.length === 0 && onDisc.length === 0) return null
  return (
    <Extras
      extras={item.extras}
      disc={
        disc && onDisc.length
          ? { itemId: item.id, file: disc, titles: onDisc }
          : undefined
      }
    />
  )
}

function Extras({
  extras,
  disc,
  inline,
}: {
  extras: ItemSummary[]
  /**
   * A disc's videos besides the film ("Title 3"): a DVD's play in the disc's page, a Blu-ray's in the player. Both come
   * back here.
   */
  disc?: {
    itemId: string
    file: ItemDetail["files"][number]
    titles: Schemas["DiscExtraResponse"][]
  }
  inline?: boolean
}) {
  return (
    <section
      className={
        inline ? "mt-4 flex flex-col gap-1" : "mt-6 flex flex-col gap-1 px-4"
      }
    >
      <h2 className="text-xs font-semibold">Extras</h2>
      <ul className="flex flex-col divide-y overflow-hidden rounded-md border">
        {extras.map((x) => {
          const row = (
            <>
              <ExtraPicture
                src={x.primary ? imageUrl(x.primary, 128) : undefined}
              />
              <Badge variant="outline" className="w-28 justify-center">
                {x.extraType ? EXTRA_TYPES[x.extraType] : "Extra"}
              </Badge>
              <span className="truncate">{x.title}</span>
              <span className="ml-auto shrink-0 text-muted-foreground tabular-nums">
                {formatRuntime(x.runtimeTicks)}
              </span>
            </>
          )
          return (
            <li key={x.id}>
              {x.isMissing ? (
                <div className="flex items-center gap-2 px-2.5 py-1.5 text-xs opacity-50">
                  {row}
                </div>
              ) : (
                // Extras keep no resume point, so they always start at the beginning.
                <Link
                  to="/play/$itemId"
                  params={{ itemId: x.id }}
                  search={{}}
                  aria-label={`Play ${x.title}`}
                  className="group/extra flex items-center gap-2 px-2.5 py-1.5 text-xs transition-colors outline-none hover:bg-muted/50 focus-visible:bg-muted/50 focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset"
                >
                  {row}
                </Link>
              )}
            </li>
          )
        })}
        {disc?.titles.map((t) => (
          <li key={t.title}>
            {/* Like any extra: from the start, no resume point. */}
            <Link
              to={disc.file.disc ? "/disc/$itemId" : "/play/$itemId"}
              params={{ itemId: disc.itemId }}
              search={{ title: t.title, fileId: disc.file.id }}
              aria-label={`Play title ${t.number}`}
              data-testid="disc-extra"
              className="group/extra flex items-center gap-2 px-2.5 py-1.5 text-xs transition-colors outline-none hover:bg-muted/50 focus-visible:bg-muted/50 focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset"
            >
              <ExtraPicture src={t.picture} testId="disc-extra-picture" />
              <Badge variant="outline" className="w-28 justify-center">
                Disc
              </Badge>
              <span className="truncate">Title {t.number}</span>
              <span className="ml-auto shrink-0 text-muted-foreground tabular-nums">
                {formatClock(t.duration)}
              </span>
            </Link>
          </li>
        ))}
      </ul>
    </section>
  )
}

/** A picture from an extra's video; the play icon until it's there, or when the video gives none. */
function ExtraPicture({ src, testId }: { src?: string; testId?: string }) {
  const [loaded, setLoaded] = useState(false)
  return (
    <span className="relative flex aspect-video w-16 shrink-0 items-center justify-center overflow-hidden rounded-sm bg-muted">
      {src && (
        <img
          src={src}
          alt=""
          data-testid={testId ?? "extra-picture"}
          className={cn("size-full object-cover", !loaded && "invisible")}
          onLoad={() => setLoaded(true)}
        />
      )}
      {!loaded && (
        <Icon
          icon={PlayIcon}
          className="absolute size-3 text-muted-foreground"
        />
      )}
    </span>
  )
}

/** "Mark all played" for a season (or "Mark all unplayed" once every episode is). */
function SeasonPlayed({ season }: { season: ItemDetail["seasons"][number] }) {
  const userData = useUserData(season.id)
  return (
    <>
      <span aria-hidden>·</span>
      <button
        type="button"
        className="rounded-sm text-foreground hover:underline"
        onClick={() => userData.mutate({ played: !season.played })}
      >
        {season.played ? "Mark all unplayed" : "Mark all played"}
      </button>
    </>
  )
}
