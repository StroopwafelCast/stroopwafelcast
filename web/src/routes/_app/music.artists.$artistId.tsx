import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute } from "@tanstack/react-router"
import { artistQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { FavoriteButton } from "@/components/media/user-data-buttons"
import { AlbumRow } from "@/components/music/album-row"
import { ArtistPicture, CoverBackdrop } from "@/components/music/cover"
import { MusicMoreMenu } from "@/components/music/music-menus"
import { useMusic } from "@/components/music/music-player"
import { TrackList } from "@/components/music/track-list"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Skeleton } from "@/components/ui/skeleton"
import { plural } from "@/lib/format"
import { PlayIcon, ShuffleIcon } from "@/lib/icons"
import { imageUrl } from "@/lib/images"

export const Route = createFileRoute("/_app/music/artists/$artistId")({
  loader: ({ context, params }) => {
    void context.queryClient.prefetchQuery(artistQuery(params.artistId))
  },
  component: ArtistPage,
})

/** An artist: their picture, Play/Shuffle (all their songs), the songs they're played most, albums, singles, compilations and where they appear. */
function ArtistPage() {
  const { artistId } = Route.useParams()
  const query = useQuery(artistQuery(artistId))
  const music = useMusic()
  if (query.isPending)
    return (
      <div className="flex items-end gap-4 p-4">
        <Skeleton className="size-32 shrink-0 rounded-full" />
        <Skeleton className="h-6 w-1/3" />
      </div>
    )
  if (!query.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        This artist isn't here any more.
      </p>
    )
  const { artist, albums, appearsOn, popular, tracks, info } = query.data
  const own = albums.filter((a) => a.type === "Album")
  const singles = albums.filter((a) => a.type === "Single")
  const compilations = albums.filter((a) => a.type === "Compilation")
  return (
    <div className="isolate flex flex-col gap-6 pb-6">
      {artist.image && <CoverBackdrop url={imageUrl(artist.image, 500)} />}
      <div className="flex flex-col gap-4 px-4 pt-4 sm:flex-row sm:items-end">
        <ArtistPicture
          image={artist.image}
          width={160}
          className="w-32 shadow-lg sm:w-40"
        />
        <div className="flex min-w-0 flex-col gap-1.5">
          <p className="text-[0.6875rem] font-medium text-muted-foreground">
            Artist
          </p>
          <h1
            className="text-xl font-semibold text-balance sm:text-2xl"
            data-testid="artist-name"
          >
            {artist.name}
          </h1>
          <p className="text-xs text-muted-foreground">
            {[
              info?.country ? countryName(info.country) : null,
              years(info?.beginYear, info?.endYear),
              artist.albumCount ? plural(artist.albumCount, "album") : null,
              plural(tracks.length, "song"),
            ]
              .filter(Boolean)
              .join(" · ")}
          </p>
          {!!info?.genres.length && (
            <div className="flex flex-wrap gap-1">
              {info.genres.map((g) => (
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
              data-testid="artist-play"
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
            <FavoriteButton item={artist} />
            <MusicMoreMenu
              size="icon-lg"
              target={{
                kind: "artist",
                id: artist.id,
                name: artist.name,
                isFavorite: artist.isFavorite,
              }}
            />
          </div>
        </div>
      </div>
      {info?.bio && <Bio text={info.bio} url={info.bioUrl} />}
      {popular.length > 0 && (
        <section aria-label="Popular">
          <h2 className="px-4 pb-1 text-xs font-semibold">Played most</h2>
          <TrackList
            tracks={popular}
            columns={{
              number: "none",
              album: true,
              plays: true,
            }}
          />
        </section>
      )}
      <div className="flex flex-col gap-6 px-4">
        <AlbumRow title="Albums" albums={own} withArtist={false} />
        <AlbumRow title="Singles" albums={singles} withArtist={false} />
        <AlbumRow
          title="Compilations"
          albums={compilations}
          withArtist={false}
        />
        <AlbumRow title="Appears on" albums={appearsOn} />
      </div>
    </div>
  )
}

/** "Sweden" for "SE", in the browser's language. */
function countryName(code: string) {
  try {
    return new Intl.DisplayNames(undefined, { type: "region" }).of(code) ?? code
  } catch {
    return code
  }
}

/** "1972–1982", "since 2015" or nothing. */
function years(
  begin: number | null | undefined,
  end: number | null | undefined
) {
  if (!begin) return null
  return end ? `${begin}–${end}` : `since ${begin}`
}

/** The first paragraph of their Wikipedia page: three lines, More for the rest, and where it's from. */
function Bio({ text, url }: { text: string; url: string | null }) {
  const [open, setOpen] = useState(false)
  return (
    <section
      aria-label="About"
      className="max-w-3xl px-4 text-xs leading-relaxed text-muted-foreground"
    >
      <p className={open ? undefined : "line-clamp-3"} data-testid="artist-bio">
        {text}
      </p>
      <p className="mt-1 flex gap-3">
        <button
          type="button"
          className="font-medium text-foreground hover:underline"
          onClick={() => setOpen(!open)}
        >
          {open ? "Less" : "More"}
        </button>
        {url && (
          <a
            href={url}
            target="_blank"
            rel="noreferrer"
            className="hover:text-foreground hover:underline"
          >
            Wikipedia
          </a>
        )}
      </p>
    </section>
  )
}
