import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { albumQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { FavoriteButton } from "@/components/media/user-data-buttons"
import { AlbumRow } from "@/components/music/album-row"
import { Cover, CoverBackdrop } from "@/components/music/cover"
import { MusicMoreMenu } from "@/components/music/music-menus"
import { useMusic } from "@/components/music/music-player"
import {
  totalSeconds,
  TrackList,
  TrackListHeader,
} from "@/components/music/track-list"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Skeleton } from "@/components/ui/skeleton"
import { formatRuntime, plural } from "@/lib/format"
import { PlayIcon, ShuffleIcon } from "@/lib/icons"
import { imageUrl } from "@/lib/images"

export const Route = createFileRoute("/_app/music/albums/$albumId")({
  loader: ({ context, params }) => {
    void context.queryClient.prefetchQuery(albumQuery(params.albumId))
  },
  component: AlbumPage,
})

const TYPE_LABEL = {
  Album: "Album",
  Single: "Single",
  Compilation: "Compilation",
} as const

/** An album: its cover, artist, year, songs and length, Play/Shuffle/heart/⋯, the songs (by disc), and more by its artist. */
function AlbumPage() {
  const { albumId } = Route.useParams()
  const query = useQuery(albumQuery(albumId))
  const music = useMusic()
  if (query.isPending)
    return (
      <div className="flex gap-4 p-4">
        <Skeleton className="size-40 shrink-0" />
        <div className="flex flex-1 flex-col gap-2 pt-10">
          <Skeleton className="h-6 w-1/3" />
          <Skeleton className="h-3 w-1/4" />
        </div>
      </div>
    )
  if (!query.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        This album isn't here any more.
      </p>
    )
  const { album, tracks, moreByArtist } = query.data
  const discs = new Set(tracks.map((t) => t.discNumber ?? 1)).size > 1
  return (
    <div className="isolate flex flex-col gap-6 pb-6">
      {album.cover && <CoverBackdrop url={imageUrl(album.cover, 500)} />}
      <div className="flex flex-col gap-4 px-4 pt-4 sm:flex-row sm:items-end">
        <Cover
          image={album.cover}
          title={album.title}
          width={192}
          className="w-40 rounded-md shadow-lg sm:w-48"
          showTitle
        />
        <div className="flex min-w-0 flex-col gap-1.5">
          <p className="text-[0.6875rem] font-medium text-muted-foreground">
            {TYPE_LABEL[album.type]}
          </p>
          <h1
            className="text-xl font-semibold text-balance sm:text-2xl"
            data-testid="album-title"
          >
            {album.title}
          </h1>
          <p className="text-xs text-muted-foreground">
            <Link
              to="/music/artists/$artistId"
              params={{ artistId: album.artist.id }}
              className="font-medium text-foreground hover:underline"
            >
              {album.artist.name}
            </Link>
            {[
              album.year,
              plural(tracks.length, "song"),
              formatRuntime(totalSeconds(tracks) * 10_000_000),
            ]
              .filter(Boolean)
              .map((part) => ` · ${part}`)}
          </p>
          {album.genres.length > 0 && (
            <div className="flex flex-wrap gap-1">
              {album.genres.slice(0, 4).map((g) => (
                <Badge key={g} variant="secondary">
                  {g}
                </Badge>
              ))}
            </div>
          )}
          <div className="mt-1 flex items-center gap-2">
            <Button
              size="lg"
              onClick={() => music.play(tracks)}
              // TV mode: the page starts here.
              data-tv-autofocus
              disabled={!tracks.length}
              data-testid="album-play"
            >
              <Icon icon={PlayIcon} data-icon="inline-start" />
              Play
            </Button>
            <Button
              size="lg"
              variant="outline"
              onClick={() => music.play(tracks, null, { shuffle: true })}
              disabled={!tracks.length}
            >
              <Icon icon={ShuffleIcon} data-icon="inline-start" />
              Shuffle
            </Button>
            <FavoriteButton item={album} />
            <MusicMoreMenu
              size="icon-lg"
              target={{
                kind: "album",
                id: album.id,
                title: album.title,
                isFavorite: album.isFavorite,
                artist: album.artist,
              }}
            />
          </div>
        </div>
      </div>
      <div>
        <TrackListHeader columns={COLUMNS} />
        <TrackList tracks={tracks} columns={COLUMNS} discs={discs} />
      </div>
      <div className="px-4">
        <AlbumRow
          title={`More by ${album.artist.name}`}
          albums={moreByArtist}
          withArtist={false}
        />
      </div>
    </div>
  )
}

const COLUMNS = { number: "track", plays: true } as const
