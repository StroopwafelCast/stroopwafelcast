import { useEffect, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useNavigate } from "@tanstack/react-router"
import { $api, type ImageRef, type Schemas } from "@/api/client"
import { albumQuery, searchQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { ButtonGlyph } from "@/components/tv/button-glyph"
import { useMusic } from "@/components/music/music-player"
import {
  Command,
  CommandDialog,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui/command"
import { Kbd } from "@/components/ui/kbd"
import { Spinner } from "@/components/ui/spinner"
import { episodeLabel } from "@/lib/format"
import { SEARCH_EVENT } from "@/lib/tv/commands"
import {
  HomeIcon,
  KitchenSinkIcon,
  LiveTvIcon,
  MoviesIcon,
  MusicIcon,
  SearchIcon,
  SettingsIcon,
  ShowsIcon,
} from "@/lib/icons"
import { imageUrl } from "@/lib/images"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"

type SearchHit = Schemas["SearchHit"]
type Destination = {
  value: string
  label: string
  to: string
  icon: typeof HomeIcon
}

const isMac =
  typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform)

/**
 * ⌘K / Ctrl+K: search movies, shows, episodes and people on the server (from 2 characters), and jump to pages. The
 * highlight moves to the first hit whenever results arrive, so Enter opens the best match.
 */
export function SearchCommand({
  tab = false,
}: {
  /** The TV layout's Search tab (Y on the controller opens it too) instead of the top bar's field. */
  tab?: boolean
}) {
  const [open, setOpen] = useState(false)
  const [text, setText] = useState("")
  const [q, setQ] = useState("")
  const [selected, setSelected] = useState("")
  const navigate = useNavigate()
  const me = useMe()
  const music = useMusic()
  const queryClient = useQueryClient()
  const libraries = $api.useQuery("get", "/api/libraries")

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key.toLowerCase() === "k" && (e.metaKey || e.ctrlKey)) {
        e.preventDefault()
        setOpen((o) => !o)
      }
    }
    // Y on a controller (TV mode).
    const onSearch = () => setOpen(true)
    window.addEventListener("keydown", onKeyDown)
    window.addEventListener(SEARCH_EVENT, onSearch)
    return () => {
      window.removeEventListener("keydown", onKeyDown)
      window.removeEventListener(SEARCH_EVENT, onSearch)
    }
  }, [])

  // Debounced: one request per pause in typing, not per key.
  useEffect(() => {
    const timer = setTimeout(() => setQ(text.trim()), 120)
    return () => clearTimeout(timer)
  }, [text])

  const searching = q.length >= 2
  const results = useQuery({
    ...searchQuery(q),
    enabled: searching,
    placeholderData: (previous) => previous,
    staleTime: 60_000,
  })
  const data = searching ? results.data : undefined

  const destinations: Destination[] = [
    { value: "go:/", label: "Home", to: "/", icon: HomeIcon },
    ...(libraries.data ?? []).map((l) => ({
      value: `go:/libraries/${l.id}`,
      label: l.name,
      to: `/libraries/${l.id}`,
      icon:
        l.type === "Shows"
          ? ShowsIcon
          : l.type === "Music"
            ? MusicIcon
            : MoviesIcon,
    })),
    {
      value: "go:/live-tv",
      label: "Live TV",
      to: "/live-tv",
      icon: LiveTvIcon,
    },
    ...(me.isAdmin
      ? [
          {
            value: "go:/admin",
            label: "Administration",
            to: "/admin",
            icon: SettingsIcon,
          },
        ]
      : []),
    ...(import.meta.env.DEV
      ? [
          {
            value: "go:/dev/kitchen-sink",
            label: "Kitchen sink",
            to: "/dev/kitchen-sink",
            icon: KitchenSinkIcon,
          },
        ]
      : []),
  ].filter((d) => d.label.toLowerCase().includes(text.trim().toLowerCase()))

  const hits = data
    ? [
        ...data.movies,
        ...data.series,
        ...data.episodes,
        ...data.artists,
        ...data.albums,
        ...data.tracks,
      ].map((h) => h.id)
    : []
  const first =
    hits[0] ??
    data?.collections[0]?.id ??
    data?.people[0]?.id ??
    destinations[0]?.value ??
    ""
  // Adjusting state during render (not in an effect): new results move the highlight to the best match.
  const [lastFirst, setLastFirst] = useState(first)
  if (first !== lastFirst) {
    setLastFirst(first)
    setSelected(first)
  }

  const close = () => {
    setOpen(false)
    setText("")
    setQ("")
  }
  const goTo = (to: string) => {
    close()
    void navigate({ to })
  }
  const openItem = (id: string) => {
    close()
    void navigate({ to: "/items/$itemId", params: { itemId: id } })
  }
  const openPerson = (id: string) => {
    close()
    void navigate({ to: "/people/$personId", params: { personId: id } })
  }
  const openArtist = (id: string) => {
    close()
    void navigate({ to: "/music/artists/$artistId", params: { artistId: id } })
  }
  const openAlbum = (id: string) => {
    close()
    void navigate({ to: "/music/albums/$albumId", params: { albumId: id } })
  }
  // A song plays within its album, from that song.
  const playSong = (hit: SearchHit) => {
    close()
    if (!hit.parentId) return
    void queryClient.fetchQuery(albumQuery(hit.parentId)).then(({ tracks }) => {
      const at = tracks.findIndex((t) => t.id === hit.id)
      if (at >= 0) music.play(tracks, at)
    })
  }
  const openCollection = (id: string) => {
    close()
    void navigate({
      to: "/collections/$collectionId",
      params: { collectionId: id },
    })
  }

  return (
    <>
      {tab ? (
        <button
          type="button"
          onClick={() => setOpen(true)}
          className="flex items-center gap-1.5 rounded-md px-3 py-1 text-sm font-medium text-muted-foreground transition-colors"
        >
          <Icon icon={SearchIcon} />
          Search
          <ButtonGlyph button="Y" />
        </button>
      ) : (
        <button
          type="button"
          onClick={() => setOpen(true)}
          className="flex h-7 w-full max-w-72 items-center gap-2 rounded-md border border-input bg-input/20 px-2 text-xs text-muted-foreground transition-colors hover:bg-input/40"
        >
          <Icon icon={SearchIcon} className="size-3.5" />
          <span className="flex-1 text-left">Search…</span>
          <Kbd>{isMac ? "⌘" : "Ctrl"} K</Kbd>
        </button>
      )}
      <CommandDialog
        open={open}
        onOpenChange={(o) => (o ? setOpen(true) : close())}
        title="Search"
        description="Search movies, shows, episodes, music and people"
      >
        <Command
          shouldFilter={false}
          value={selected}
          onValueChange={setSelected}
        >
          <CommandInput
            placeholder="Search movies, shows, music, people…"
            value={text}
            onValueChange={setText}
          />
          <CommandList>
            <CommandEmpty>
              {searching && results.isFetching ? (
                <Spinner className="mx-auto" />
              ) : (
                "No results."
              )}
            </CommandEmpty>
            {data && data.movies.length > 0 && (
              <CommandGroup heading="Movies">
                {data.movies.map((h) => (
                  <HitItem key={h.id} hit={h} onSelect={() => openItem(h.id)} />
                ))}
              </CommandGroup>
            )}
            {data && data.series.length > 0 && (
              <CommandGroup heading="Shows">
                {data.series.map((h) => (
                  <HitItem key={h.id} hit={h} onSelect={() => openItem(h.id)} />
                ))}
              </CommandGroup>
            )}
            {data && data.episodes.length > 0 && (
              <CommandGroup heading="Episodes">
                {data.episodes.map((h) => (
                  <HitItem key={h.id} hit={h} onSelect={() => openItem(h.id)} />
                ))}
              </CommandGroup>
            )}
            {data && data.artists.length > 0 && (
              <CommandGroup heading="Artists">
                {data.artists.map((h) => (
                  <CommandItem
                    key={h.id}
                    value={h.id}
                    onSelect={() => openArtist(h.id)}
                  >
                    <Thumb
                      image={h.image}
                      title={h.title}
                      className="aspect-square rounded-full"
                    />
                    <span className="truncate">{h.title}</span>
                  </CommandItem>
                ))}
              </CommandGroup>
            )}
            {data && data.albums.length > 0 && (
              <CommandGroup heading="Albums">
                {data.albums.map((h) => (
                  <MusicHit
                    key={h.id}
                    hit={h}
                    onSelect={() => openAlbum(h.id)}
                  />
                ))}
              </CommandGroup>
            )}
            {data && data.tracks.length > 0 && (
              <CommandGroup heading="Songs">
                {data.tracks.map((h) => (
                  <MusicHit key={h.id} hit={h} onSelect={() => playSong(h)} />
                ))}
              </CommandGroup>
            )}
            {data && data.collections.length > 0 && (
              <CommandGroup heading="Collections">
                {data.collections.map((c) => (
                  <CommandItem
                    key={c.id}
                    value={c.id}
                    onSelect={() => openCollection(c.id)}
                  >
                    <Thumb image={c.poster} title={c.name} />
                    <span className="flex min-w-0 flex-1 items-center gap-2">
                      <span className="truncate">{c.name}</span>
                      <span className="ml-auto shrink-0 text-[0.625rem] text-muted-foreground">
                        {c.count} {c.count === 1 ? "movie" : "movies"}
                      </span>
                    </span>
                  </CommandItem>
                ))}
              </CommandGroup>
            )}
            {data && data.people.length > 0 && (
              <CommandGroup heading="People">
                {data.people.map((p) => (
                  <CommandItem
                    key={p.id}
                    value={p.id}
                    onSelect={() => openPerson(p.id)}
                  >
                    <Thumb
                      image={p.image}
                      title={p.name}
                      className="aspect-square rounded-full"
                    />
                    <span className="truncate">{p.name}</span>
                  </CommandItem>
                ))}
              </CommandGroup>
            )}
            {destinations.length > 0 && (
              <CommandGroup heading="Go to">
                {destinations.map((d) => (
                  <CommandItem
                    key={d.value}
                    value={d.value}
                    onSelect={() => goTo(d.to)}
                  >
                    <Icon icon={d.icon} />
                    {d.label}
                  </CommandItem>
                ))}
              </CommandGroup>
            )}
          </CommandList>
        </Command>
      </CommandDialog>
    </>
  )
}

function HitItem({ hit, onSelect }: { hit: SearchHit; onSelect: () => void }) {
  const episode = hit.kind === "Episode"
  return (
    <CommandItem value={hit.id} onSelect={onSelect}>
      <Thumb
        image={hit.image}
        title={hit.title}
        className={episode ? "aspect-video" : "aspect-2/3"}
      />
      <span className="flex min-w-0 flex-col">
        <span className="truncate">{hit.title}</span>
        {episode ? (
          <span className="truncate text-[0.6875rem] text-muted-foreground">
            {[hit.seriesTitle, episodeLabel(hit)].filter(Boolean).join(" · ")}
          </span>
        ) : (
          hit.year && (
            <span className="text-[0.6875rem] text-muted-foreground tabular-nums">
              {hit.year}
            </span>
          )
        )}
      </span>
    </CommandItem>
  )
}

/** An album or a song: its cover, the title, the artist below. */
function MusicHit({ hit, onSelect }: { hit: SearchHit; onSelect: () => void }) {
  return (
    <CommandItem value={hit.id} onSelect={onSelect}>
      <Thumb image={hit.image} title={hit.title} className="aspect-square" />
      <span className="flex min-w-0 flex-col">
        <span className="truncate">{hit.title}</span>
        {hit.subtitle && (
          <span className="truncate text-[0.6875rem] text-muted-foreground">
            {hit.subtitle}
          </span>
        )}
      </span>
    </CommandItem>
  )
}

function Thumb({
  image,
  title,
  className,
}: {
  image: ImageRef | null
  title: string
  className?: string
}) {
  return (
    <span
      className={cn(
        "h-8 shrink-0 overflow-hidden rounded-[3px] bg-muted",
        className
      )}
    >
      {image ? (
        <img
          src={imageUrl(image, 160)}
          alt=""
          className="size-full object-cover"
        />
      ) : (
        <PlaceholderArt title={title} showTitle={false} />
      )}
    </span>
  )
}
