import { useMemo, useState } from "react"
import { createFileRoute, notFound } from "@tanstack/react-router"
import {
  createColumnHelper,
  createSortedRowModel,
  flexRender,
  rowSortingFeature,
  sortFn_alphanumeric,
  sortFn_basic,
  sortFn_datetime,
  tableFeatures,
  useTable,
} from "@tanstack/react-table"
import { toast } from "sonner"
import { Icon } from "@/components/icon"
import { EpisodeRow } from "@/components/media/episode-row"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { PosterCard } from "@/components/media/poster-card"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import { Avatar, AvatarFallback } from "@/components/ui/avatar"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import {
  ContextMenu,
  ContextMenuContent,
  ContextMenuItem,
  ContextMenuSeparator,
  ContextMenuTrigger,
} from "@/components/ui/context-menu"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
} from "@/components/ui/dialog"
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuShortcut,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import {
  Empty,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@/components/ui/empty"
import { Field, FieldLabel } from "@/components/ui/field"
import {
  HoverCard,
  HoverCardContent,
  HoverCardTrigger,
} from "@/components/ui/hover-card"
import { Input } from "@/components/ui/input"
import {
  InputGroup,
  InputGroupAddon,
  InputGroupInput,
} from "@/components/ui/input-group"
import { Kbd } from "@/components/ui/kbd"
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover"
import { Progress } from "@/components/ui/progress"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import {
  Sheet,
  SheetContent,
  SheetDescription,
  SheetHeader,
  SheetTitle,
  SheetTrigger,
} from "@/components/ui/sheet"
import { Skeleton } from "@/components/ui/skeleton"
import { Slider } from "@/components/ui/slider"
import { Spinner } from "@/components/ui/spinner"
import { Switch } from "@/components/ui/switch"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group"
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip"
import {
  ArrowDownIcon,
  ArrowUpIcon,
  CheckIcon,
  FavouriteIcon,
  FilterIcon,
  GridIcon,
  InfoIcon,
  ListIcon,
  MoreIcon,
  MoviesIcon,
  PlayIcon,
  SearchIcon,
  SortIcon,
  StarIcon,
  TableIcon,
} from "@/lib/icons"
import {
  sampleEpisodes,
  sampleMovies,
  type SampleMovie,
} from "@/lib/sample-data"

export const Route = createFileRoute("/_app/dev/kitchen-sink")({
  beforeLoad: () => {
    if (!import.meta.env.DEV) throw notFound()
  },
  component: KitchenSink,
})

const SECTIONS = [
  "Table",
  "Media",
  "Buttons",
  "Forms",
  "Overlays",
  "Feedback",
] as const

function KitchenSink() {
  return (
    <div className="flex flex-col">
      <div className="sticky top-10 z-10 flex h-9 items-center gap-3 border-b bg-background px-4">
        <h1 className="text-xs font-semibold">Kitchen sink</h1>
        <nav className="flex gap-1">
          {SECTIONS.map((s) => (
            <a
              key={s}
              href={`#${s.toLowerCase()}`}
              className="rounded px-1.5 py-0.5 text-xs text-muted-foreground hover:bg-muted hover:text-foreground"
            >
              {s}
            </a>
          ))}
        </nav>
      </div>
      <TableSection />
      <div className="flex flex-col gap-8 p-4">
        <MediaSection />
        <ButtonsSection />
        <FormsSection />
        <OverlaysSection />
        <FeedbackSection />
      </div>
    </div>
  )
}

function Section({
  id,
  title,
  children,
}: {
  id: string
  title: string
  children: React.ReactNode
}) {
  return (
    <section id={id} className="flex scroll-mt-20 flex-col gap-3">
      <h2 className="text-xs font-semibold tracking-wide text-muted-foreground uppercase">
        {title}
      </h2>
      {children}
    </section>
  )
}

// ---- Table: a full-height, 100-row library table to judge density ---------------------------------

const features = tableFeatures({
  rowSortingFeature,
  sortedRowModel: createSortedRowModel(),
  sortFns: {
    alphanumeric: sortFn_alphanumeric,
    basic: sortFn_basic,
    datetime: sortFn_datetime,
  },
})
const col = createColumnHelper<typeof features, SampleMovie>()
const dateFormat = new Intl.DateTimeFormat(undefined, {
  day: "numeric",
  month: "short",
  year: "numeric",
})

const columns = col.columns([
  col.accessor("title", {
    header: "Title",
    sortFn: "alphanumeric",
    cell: (info) => (
      <span className="flex items-center gap-2">
        <span className="aspect-2/3 h-5 shrink-0 overflow-hidden rounded-[3px]">
          <PlaceholderArt title={info.getValue()} showTitle={false} />
        </span>
        <span className="truncate font-medium">{info.getValue()}</span>
      </span>
    ),
  }),
  col.accessor("year", { header: "Year", sortFn: "basic" }),
  col.accessor("rating", {
    header: "Rating",
    sortFn: "basic",
    cell: (info) => (
      <span className="inline-flex items-center gap-1 tabular-nums">
        <Icon icon={StarIcon} className="size-3 text-amber-400" />
        {info.getValue().toFixed(1)}
      </span>
    ),
  }),
  col.accessor("runtime", {
    header: "Runtime",
    sortFn: "basic",
    cell: (info) =>
      `${Math.floor(info.getValue() / 60)}h ${info.getValue() % 60}m`,
  }),
  col.accessor((m) => m.genres.join(", "), {
    id: "genres",
    header: "Genres",
    enableSorting: false,
    cell: (info) => (
      <span className="text-muted-foreground">{info.getValue()}</span>
    ),
  }),
  col.accessor("added", {
    header: "Added",
    sortFn: "datetime",
    cell: (info) => dateFormat.format(info.getValue()),
  }),
  col.accessor("played", {
    header: "Played",
    sortFn: "basic",
    cell: (info) =>
      info.getValue() ? (
        <Icon
          icon={CheckIcon}
          className="size-3.5 text-primary"
          strokeWidth={2.5}
        />
      ) : info.row.original.progress ? (
        <Progress
          value={info.row.original.progress * 100}
          className="h-1 w-12"
        />
      ) : null,
  }),
])

function TableSection() {
  const data = useMemo(() => sampleMovies(100), [])
  const table = useTable({ features, columns, data })

  return (
    <section id="table" className="flex scroll-mt-20 flex-col">
      <div className="flex h-9 items-center gap-2 border-b px-4">
        <span className="text-xs font-semibold">Movies</span>
        <span className="text-xs text-muted-foreground">
          {data.length} items
        </span>
        <div className="ml-auto flex items-center gap-1.5">
          <InputGroup className="h-7 w-48">
            <InputGroupAddon>
              <Icon icon={SearchIcon} />
            </InputGroupAddon>
            <InputGroupInput placeholder="Filter…" />
          </InputGroup>
          <Button variant="outline" size="sm">
            <Icon icon={FilterIcon} data-icon="inline-start" />
            Filters
          </Button>
          <ToggleGroup
            variant="outline"
            size="sm"
            defaultValue={["table"]}
            spacing={0}
          >
            <ToggleGroupItem value="grid" aria-label="Grid">
              <Icon icon={GridIcon} />
            </ToggleGroupItem>
            <ToggleGroupItem value="table" aria-label="Table">
              <Icon icon={TableIcon} />
            </ToggleGroupItem>
          </ToggleGroup>
        </div>
      </div>
      {/* Fills the viewport below the top bar + toolbars, like the real library table view will. */}
      <div
        className="h-[calc(100svh-6.75rem)] overflow-auto"
        data-testid="density-table"
      >
        <Table>
          <TableHeader className="sticky top-0 z-[1] bg-[color-mix(in_oklab,var(--muted)_50%,var(--background))] shadow-[inset_0_-1px_0_var(--border)]">
            {table.getHeaderGroups().map((group) => (
              <TableRow key={group.id} className="hover:bg-transparent">
                {group.headers.map((header) => {
                  const sorted = header.column.getIsSorted()
                  return (
                    <TableHead key={header.id} className="first:pl-4">
                      {header.column.getCanSort() ? (
                        <button
                          type="button"
                          onClick={header.column.getToggleSortingHandler()}
                          className="-ml-1 inline-flex items-center gap-1 rounded px-1 py-0.5 hover:bg-muted"
                        >
                          {flexRender(
                            header.column.columnDef.header,
                            header.getContext()
                          )}
                          <Icon
                            icon={
                              sorted === "asc"
                                ? ArrowUpIcon
                                : sorted === "desc"
                                  ? ArrowDownIcon
                                  : SortIcon
                            }
                            className={sorted ? "size-3" : "size-3 opacity-40"}
                          />
                        </button>
                      ) : (
                        flexRender(
                          header.column.columnDef.header,
                          header.getContext()
                        )
                      )}
                    </TableHead>
                  )
                })}
              </TableRow>
            ))}
          </TableHeader>
          <TableBody>
            {table.getRowModel().rows.map((row) => (
              <TableRow key={row.id}>
                {row.getAllCells().map((cell) => (
                  <TableCell key={cell.id} className="max-w-64 py-1 first:pl-4">
                    {flexRender(cell.column.columnDef.cell, cell.getContext())}
                  </TableCell>
                ))}
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </div>
    </section>
  )
}

// ---- Media: posters, hero header, episodes, cast ---------------------------------------------------

function MediaSection() {
  const movies = useMemo(() => sampleMovies(16), [])
  return (
    <Section id="media" title="Media">
      <div className="relative overflow-hidden rounded-lg border">
        <div className="absolute inset-0 opacity-60">
          <PlaceholderArt
            title="The Northern Frontier backdrop"
            showTitle={false}
          />
        </div>
        <div className="absolute inset-0 bg-linear-to-t from-background via-background/70 to-transparent" />
        <div className="relative flex gap-4 p-4 pt-24">
          <div className="aspect-2/3 w-32 shrink-0 overflow-hidden rounded-md shadow-lg ring-1 ring-foreground/10">
            <PlaceholderArt title="The Northern Frontier" />
          </div>
          <div className="flex min-w-0 flex-col justify-end gap-1.5">
            <h3 className="text-xl font-semibold tracking-tight">
              The Northern Frontier
            </h3>
            <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
              <span>2019</span>·<span>2h 14m</span>·
              <Badge variant="outline">12</Badge>
              <span className="inline-flex items-center gap-1">
                <Icon icon={StarIcon} className="size-3 text-amber-400" />
                7.8
              </span>
            </div>
            <div className="flex flex-wrap gap-1">
              {["Drama", "Adventure", "History"].map((g) => (
                <Badge key={g} variant="secondary">
                  {g}
                </Badge>
              ))}
            </div>
            <p className="line-clamp-3 max-w-2xl text-sm/relaxed text-foreground/85">
              A cartographer joins an expedition to chart the last unmapped
              coastline, only to find the maps were never the point.
            </p>
            <div className="flex gap-1.5 pt-1">
              <Button size="lg">
                <Icon icon={PlayIcon} data-icon="inline-start" />
                Resume 1:02:13
              </Button>
              <Button size="lg" variant="outline">
                <Icon icon={CheckIcon} data-icon="inline-start" />
                Played
              </Button>
              <Button size="icon-lg" variant="outline" aria-label="Favourite">
                <Icon icon={FavouriteIcon} />
              </Button>
              <Button size="icon-lg" variant="ghost" aria-label="More">
                <Icon icon={MoreIcon} />
              </Button>
            </div>
          </div>
        </div>
      </div>

      <div className="grid grid-cols-[repeat(auto-fill,minmax(7.5rem,1fr))] gap-x-3 gap-y-4">
        {movies.map((m) => (
          <PosterCard
            key={m.id}
            title={m.title}
            subtitle={String(m.year)}
            played={m.played}
            progress={m.progress}
          />
        ))}
      </div>

      <div className="flex gap-3 overflow-x-auto pb-1">
        {[
          "Ada Lindqvist",
          "Marco Bellini",
          "Yusuf Demir",
          "Hana Sato",
          "Lucas Moreau",
          "Priya Nair",
          "Tom Okafor",
          "Eva Novak",
        ].map((name, i) => (
          <div
            key={name}
            className="flex w-20 shrink-0 flex-col items-center gap-1 text-center"
          >
            <Avatar className="size-16">
              <AvatarFallback className="text-sm">
                {name
                  .split(" ")
                  .map((p) => p[0])
                  .join("")}
              </AvatarFallback>
            </Avatar>
            <span className="line-clamp-1 text-xs font-medium">{name}</span>
            <span className="line-clamp-1 text-[0.6875rem] text-muted-foreground">
              {
                [
                  "Captain",
                  "Navigator",
                  "Herself",
                  "Dr. Ilse",
                  "The Cook",
                  "Mira",
                  "Jonas",
                  "Narrator",
                ][i]
              }
            </span>
          </div>
        ))}
      </div>

      <Tabs defaultValue="s1">
        <TabsList>
          <TabsTrigger value="s1">Season 1</TabsTrigger>
          <TabsTrigger value="s2">Season 2</TabsTrigger>
          <TabsTrigger value="s0">Specials</TabsTrigger>
        </TabsList>
        <TabsContent value="s1" className="flex max-w-3xl flex-col">
          {sampleEpisodes.map((e) => (
            <EpisodeRow key={e.number} {...e} />
          ))}
        </TabsContent>
        <TabsContent value="s2" className="text-xs text-muted-foreground">
          Season 2 episodes…
        </TabsContent>
        <TabsContent value="s0" className="text-xs text-muted-foreground">
          Specials…
        </TabsContent>
      </Tabs>
    </Section>
  )
}

// ---- Buttons ----------------------------------------------------------------------------------------

function ButtonsSection() {
  const variants = [
    "default",
    "secondary",
    "outline",
    "ghost",
    "destructive",
    "link",
  ] as const
  const sizes = ["xs", "sm", "default", "lg"] as const
  return (
    <Section id="buttons" title="Buttons & badges">
      <div className="flex flex-col gap-2">
        {sizes.map((size) => (
          <div key={size} className="flex flex-wrap items-center gap-2">
            <span className="w-14 text-[0.6875rem] text-muted-foreground">
              {size}
            </span>
            {variants.map((v) => (
              <Button key={v} variant={v} size={size}>
                {v}
              </Button>
            ))}
            <Button size={size} variant="outline">
              <Icon icon={PlayIcon} data-icon="inline-start" />
              With icon
            </Button>
            <Button size={size} disabled>
              <Spinner data-icon="inline-start" />
              Loading
            </Button>
          </div>
        ))}
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <Badge>Default</Badge>
        <Badge variant="secondary">4K</Badge>
        <Badge variant="outline">HEVC</Badge>
        <Badge variant="outline">DTS-HD MA 7.1</Badge>
        <Badge variant="destructive">Missing</Badge>
        <Kbd>Space</Kbd>
        <Kbd>⌘ K</Kbd>
      </div>
    </Section>
  )
}

// ---- Forms ----------------------------------------------------------------------------------------

function FormsSection() {
  const [volume, setVolume] = useState<number | readonly number[]>([70])
  return (
    <Section id="forms" title="Forms">
      <div className="grid max-w-3xl grid-cols-1 gap-4 sm:grid-cols-2">
        <Field>
          <FieldLabel htmlFor="ks-input">Text input</FieldLabel>
          <Input id="ks-input" placeholder="Search titles" />
        </Field>
        <Field>
          <FieldLabel>Select</FieldLabel>
          <Select
            items={[
              { value: "title", label: "Title" },
              { value: "added", label: "Date added" },
              { value: "year", label: "Year" },
            ]}
            defaultValue="added"
          >
            <SelectTrigger className="w-full">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="title">Title</SelectItem>
              <SelectItem value="added">Date added</SelectItem>
              <SelectItem value="year">Year</SelectItem>
            </SelectContent>
          </Select>
        </Field>
        <Field orientation="horizontal">
          <Switch id="ks-switch" defaultChecked />
          <FieldLabel htmlFor="ks-switch" className="font-normal">
            Prefer local artwork
          </FieldLabel>
        </Field>
        <Field orientation="horizontal">
          <Checkbox id="ks-check" />
          <FieldLabel htmlFor="ks-check" className="font-normal">
            Show unplayed only
          </FieldLabel>
        </Field>
        <Field>
          <FieldLabel>
            Volume {Array.isArray(volume) ? volume[0] : volume}
          </FieldLabel>
          <Slider value={volume} onValueChange={setVolume} max={100} />
        </Field>
        <Field>
          <FieldLabel>View</FieldLabel>
          <ToggleGroup variant="outline" defaultValue={["grid"]}>
            <ToggleGroupItem value="grid">
              <Icon icon={GridIcon} />
              Grid
            </ToggleGroupItem>
            <ToggleGroupItem value="list">
              <Icon icon={ListIcon} />
              List
            </ToggleGroupItem>
            <ToggleGroupItem value="table">
              <Icon icon={TableIcon} />
              Table
            </ToggleGroupItem>
          </ToggleGroup>
        </Field>
      </div>
    </Section>
  )
}

// ---- Overlays -------------------------------------------------------------------------------------

function OverlaysSection() {
  return (
    <Section id="overlays" title="Overlays">
      <div className="flex flex-wrap items-center gap-2">
        <Dialog>
          <DialogTrigger render={<Button variant="outline" />}>
            Dialog
          </DialogTrigger>
          <DialogContent>
            <DialogHeader>
              <DialogTitle>Identify “Sintel”</DialogTitle>
              <DialogDescription>
                Pick the correct match from TMDB.
              </DialogDescription>
            </DialogHeader>
            <Input placeholder="Search TMDB…" defaultValue="Sintel" />
            <DialogFooter>
              <DialogClose render={<Button variant="ghost" />}>
                Cancel
              </DialogClose>
              <Button>Apply</Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>

        <Sheet>
          <SheetTrigger render={<Button variant="outline" />}>
            Sheet
          </SheetTrigger>
          <SheetContent>
            <SheetHeader>
              <SheetTitle>Media info</SheetTitle>
              <SheetDescription>Sintel (2010).mkv · 2.6 GB</SheetDescription>
            </SheetHeader>
            <div className="px-4 text-xs text-muted-foreground">
              Video: H.264 1080p · Audio: AC-3 5.1 (eng) · Subtitles: SRT (eng,
              nld)
            </div>
          </SheetContent>
        </Sheet>

        <DropdownMenu>
          <DropdownMenuTrigger render={<Button variant="outline" />}>
            Dropdown
          </DropdownMenuTrigger>
          <DropdownMenuContent className="w-48">
            <DropdownMenuItem>
              <Icon icon={PlayIcon} />
              Play
              <DropdownMenuShortcut>⏎</DropdownMenuShortcut>
            </DropdownMenuItem>
            <DropdownMenuItem>
              <Icon icon={CheckIcon} />
              Mark played
            </DropdownMenuItem>
            <DropdownMenuCheckboxItem checked>
              Favourite
            </DropdownMenuCheckboxItem>
            <DropdownMenuSeparator />
            <DropdownMenuItem variant="destructive">
              Remove from library
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>

        <Popover>
          <PopoverTrigger render={<Button variant="outline" />}>
            Popover
          </PopoverTrigger>
          <PopoverContent className="w-64 text-xs">
            <p className="font-medium">20:30 – 21:25 · Nieuwsuur</p>
            <p className="mt-1 text-muted-foreground">
              Actualiteitenprogramma met achtergronden bij het nieuws.
            </p>
          </PopoverContent>
        </Popover>

        <Tooltip>
          <TooltipTrigger
            render={<Button variant="outline" size="icon" aria-label="Info" />}
          >
            <Icon icon={InfoIcon} />
          </TooltipTrigger>
          <TooltipContent>Tooltip, 300 ms delay</TooltipContent>
        </Tooltip>

        <HoverCard>
          <HoverCardTrigger render={<Button variant="link" />}>
            Hover card
          </HoverCardTrigger>
          <HoverCardContent className="w-60 text-xs">
            <p className="font-medium">Ada Lindqvist</p>
            <p className="text-muted-foreground">
              Born 1984 · 12 titles in your library
            </p>
          </HoverCardContent>
        </HoverCard>

        <Button
          variant="outline"
          onClick={() =>
            toast.success("Scan finished", { description: "112 movies, 3 new" })
          }
        >
          Toast
        </Button>

        <ContextMenu>
          <ContextMenuTrigger className="flex h-7 items-center rounded-md border border-dashed px-3 text-xs text-muted-foreground">
            Right-click me
          </ContextMenuTrigger>
          <ContextMenuContent className="w-44">
            <ContextMenuItem>Play</ContextMenuItem>
            <ContextMenuItem>Mark played</ContextMenuItem>
            <ContextMenuSeparator />
            <ContextMenuItem>Identify…</ContextMenuItem>
            <ContextMenuItem>Refresh metadata</ContextMenuItem>
          </ContextMenuContent>
        </ContextMenu>
      </div>
    </Section>
  )
}

// ---- Feedback -------------------------------------------------------------------------------------

function FeedbackSection() {
  return (
    <Section id="feedback" title="Feedback">
      <div className="grid max-w-3xl gap-3">
        <Alert>
          <Icon icon={InfoIcon} />
          <AlertTitle>Library offline</AlertTitle>
          <AlertDescription>
            The NAS share isn't reachable. Nothing will be removed until it's
            back.
          </AlertDescription>
        </Alert>
        <Alert variant="destructive">
          <Icon icon={InfoIcon} />
          <AlertTitle>Can't play this file</AlertTitle>
          <AlertDescription>
            This browser can't play HEVC video, and the server has no ffmpeg to
            transcode it.
          </AlertDescription>
        </Alert>
        <div className="flex items-center gap-3">
          <span className="w-24 text-xs text-muted-foreground">
            Scanning 42%
          </span>
          <Progress value={42} className="max-w-64" />
          <Spinner />
        </div>
        <div className="flex gap-3">
          {Array.from({ length: 5 }, (_, i) => (
            <div key={i} className="flex w-24 flex-col gap-1">
              <Skeleton className="aspect-2/3 w-full" />
              <Skeleton className="h-3 w-3/4" />
            </div>
          ))}
        </div>
        <Empty className="border">
          <EmptyHeader>
            <EmptyMedia variant="icon">
              <Icon icon={MoviesIcon} />
            </EmptyMedia>
            <EmptyTitle>No results</EmptyTitle>
            <EmptyDescription>No titles match these filters.</EmptyDescription>
          </EmptyHeader>
        </Empty>
      </div>
    </Section>
  )
}
