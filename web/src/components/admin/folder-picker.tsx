import { useEffect, useMemo, useRef, useState, type ReactNode } from "react"
import {
  keepPreviousData,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query"
import { useVirtualizer } from "@tanstack/react-virtual"
import {
  ApiError,
  fetchClient,
  unwrap,
  type BrowseEntry,
  type BrowsePlace,
} from "@/api/client"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Spinner } from "@/components/ui/spinner"
import { useIsMobile } from "@/hooks/use-mobile"
import { formatBytes } from "@/lib/format"
import {
  CloseIcon,
  DiskIcon,
  FileIcon,
  FolderIcon,
  HomeIcon,
  LibraryIcon,
  NetworkShareIcon,
  NewFolderIcon,
  ParentFolderIcon,
  RecordIcon,
  SystemIcon,
} from "@/lib/icons"
import { isAbsolutePath, parentPath } from "@/lib/paths"
import { cn } from "@/lib/utils"

/** A folder, or a playlist (M3U/PLS) or guide (XMLTV) file. */
export type PickMode = "folder" | "playlist" | "guide"

const TITLES: Record<PickMode, string> = {
  folder: "Choose a folder",
  playlist: "Choose a playlist",
  guide: "Choose a guide",
}

const ROW = 28

/**
 * A Browse button for a path field: opens the server's folders in a dialog and puts the chosen folder or file in the
 * field. `value` is where it opens; without a path in it, the folder that `near` is in, else the first place.
 * `forMedia`: for a library's folder, so without the server's own data folder.
 */
export function BrowseButton({
  value,
  near,
  mode = "folder",
  allowNewFolder = false,
  forMedia = false,
  onPick,
}: {
  value: string
  near?: string
  mode?: PickMode
  allowNewFolder?: boolean
  forMedia?: boolean
  onPick: (path: string) => void
}) {
  const [open, setOpen] = useState(false)
  const path = value.trim()
  const start = isAbsolutePath(path)
    ? path
    : near && isAbsolutePath(near)
      ? parentPath(near)
      : null
  return (
    <>
      <Button
        type="button"
        variant="outline"
        size="icon"
        aria-label="Browse"
        title="Browse"
        onClick={() => setOpen(true)}
      >
        <Icon icon={FolderIcon} />
      </Button>
      <Dialog open={open} onOpenChange={setOpen}>
        <DialogContent className="grid-cols-[minmax(0,1fr)] gap-3 sm:max-w-4xl">
          {open && (
            <FolderBrowser
              start={start}
              mode={mode}
              allowNewFolder={allowNewFolder}
              forMedia={forMedia}
              onPick={(path) => {
                onPick(path)
                setOpen(false)
              }}
            />
          )}
        </DialogContent>
      </Dialog>
    </>
  )
}

function FolderBrowser({
  start,
  mode,
  allowNewFolder,
  forMedia,
  onPick,
}: {
  start: string | null
  mode: PickMode
  allowNewFolder: boolean
  forMedia: boolean
  onPick: (path: string) => void
}) {
  const mobile = useIsMobile()
  const queryClient = useQueryClient()
  const places = useQuery({
    queryKey: ["get", "/api/system/places"],
    queryFn: () => unwrap(fetchClient.GET("/api/system/places")),
  })
  // Where it opens: `start`, else the first place. "" is the top: / (Linux) or the drives (Windows).
  const [opened, setPath] = useState<string | null>(start)
  const offered = (places.data ?? []).filter((p) => !forMedia || !p.serverData)
  const path = opened ?? (places.data ? (offered[0]?.path ?? "") : null)

  const files = mode === "folder" ? undefined : mode
  const listing = useQuery({
    queryKey: ["get", "/api/system/browse", path, files],
    queryFn: () =>
      unwrap(
        fetchClient.GET("/api/system/browse", {
          params: { query: { path: path ?? "", ...(files ? { files } : {}) } },
        })
      ),
    enabled: path !== null,
    placeholderData: keepPreviousData,
    retry: false,
  })
  const shown = listing.data
  const [typed, setTyped] = useState(start ?? "")
  const [selected, setSelected] = useState<string | null>(null)
  // A new folder shown: its path in the field, the file asked for (or nothing) selected.
  const [synced, setSynced] = useState<typeof shown>(undefined)
  if (shown && !listing.isPlaceholderData && shown !== synced) {
    setSynced(shown)
    setTyped(shown.path)
    setSelected(
      shown.selected
        ? (shown.entries.find((e) => e.name === shown.selected)?.path ?? null)
        : null
    )
  }

  const pathError =
    listing.error instanceof ApiError
      ? (listing.error.fieldError("path") ?? listing.error.message)
      : null
  const entries = useMemo(() => shown?.entries ?? [], [shown])
  const selectedEntry = entries.find((e) => e.path === selected) ?? null
  const target =
    mode === "folder"
      ? selectedEntry?.isFolder
        ? selectedEntry.path
        : (shown?.path ?? null)
      : selectedEntry && !selectedEntry.isFolder
        ? selectedEntry.path
        : null

  const open = (to: string) => {
    setSelected(null)
    setPath(to)
  }
  // The folder above; "" (Windows' drives) is one too.
  const parent = shown?.parent ?? null
  const up = () => {
    if (parent !== null) open(parent)
  }
  const activate = (entry: BrowseEntry) =>
    entry.isFolder ? open(entry.path) : onPick(entry.path)

  const [naming, setNaming] = useState(false)
  const [name, setName] = useState("")
  const make = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/system/folders", {
          body: { parent: shown?.path ?? "", name },
        })
      ),
    onSuccess: (made) => {
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/browse"],
      })
      setNaming(false)
      setName("")
      open(made.path)
    },
  })
  const makeError =
    make.error instanceof ApiError
      ? (make.error.fieldError("name") ??
        make.error.fieldError("parent") ??
        make.error.message)
      : null

  return (
    <>
      <DialogHeader>
        <DialogTitle>{TITLES[mode]}</DialogTitle>
      </DialogHeader>

      <div className="flex flex-col gap-1">
        <div className="flex items-center gap-1.5">
          <Button
            type="button"
            variant="outline"
            size="icon"
            aria-label="Up"
            title="Up"
            disabled={parent === null}
            onClick={up}
          >
            <Icon icon={ParentFolderIcon} />
          </Button>
          <Input
            aria-label="Path"
            value={typed}
            onChange={(e) => setTyped(e.target.value)}
            onKeyDown={(e) => {
              if (e.key !== "Enter") return
              e.preventDefault()
              if (typed.trim()) open(typed.trim())
            }}
            className="font-mono text-xs"
            aria-invalid={!!pathError || undefined}
            spellCheck={false}
            autoCapitalize="none"
            autoCorrect="off"
          />
        </div>
        {pathError && (
          <p className="text-[0.6875rem] text-destructive">{pathError}</p>
        )}
      </div>

      <div className="flex min-h-0 flex-col gap-2 md:flex-row">
        {mobile ? (
          <PlaceSelect places={offered} current={shown?.path} onOpen={open} />
        ) : (
          <PlaceList places={offered} current={shown?.path} onOpen={open} />
        )}
        <div className="flex min-w-0 flex-1 flex-col gap-1">
          {naming && (
            <form
              className="flex items-center gap-1.5"
              onSubmit={(e) => {
                e.preventDefault()
                // React passes events up through the dialog's portal: the form the Browse button is in would submit.
                e.stopPropagation()
                if (name.trim()) make.mutate()
              }}
            >
              <Input
                aria-label="Folder name"
                autoFocus
                value={name}
                onChange={(e) => setName(e.target.value)}
                aria-invalid={!!makeError || undefined}
                spellCheck={false}
                autoCapitalize="none"
                autoCorrect="off"
              />
              <Button
                type="submit"
                size="sm"
                disabled={!name.trim() || make.isPending}
              >
                Make
              </Button>
              <Button
                type="button"
                variant="ghost"
                size="icon"
                aria-label="Cancel"
                onClick={() => {
                  setNaming(false)
                  make.reset()
                }}
              >
                <Icon icon={CloseIcon} />
              </Button>
            </form>
          )}
          {makeError && (
            <p className="text-[0.6875rem] text-destructive">{makeError}</p>
          )}
          <EntryList
            entries={entries}
            loading={listing.isPending || listing.isFetching}
            error={shown?.error ?? null}
            empty={
              mode === "folder"
                ? "No folders here."
                : mode === "playlist"
                  ? "No folders or playlists here."
                  : "No folders or guides here."
            }
            truncated={!!shown?.truncated}
            selected={selected}
            onSelect={setSelected}
            onActivate={activate}
            onUp={up}
          />
        </div>
      </div>

      <DialogFooter className="items-center gap-2 sm:justify-between">
        <span
          className="w-full min-w-0 truncate font-mono text-[0.6875rem] text-muted-foreground sm:w-auto"
          title={target ?? undefined}
        >
          {target}
        </span>
        <div className="flex shrink-0 items-center gap-2">
          {allowNewFolder && !naming && (
            <Button
              type="button"
              variant="ghost"
              disabled={!shown || !!shown.error}
              onClick={() => setNaming(true)}
            >
              <Icon icon={NewFolderIcon} data-icon="inline-start" />
              New folder
            </Button>
          )}
          <DialogClose render={<Button type="button" variant="ghost" />}>
            Cancel
          </DialogClose>
          <Button
            type="button"
            disabled={!target}
            onClick={() => target && onPick(target)}
          >
            Choose
          </Button>
        </div>
      </DialogFooter>
    </>
  )
}

const GROUPS: { key: string; label: string }[] = [
  { key: "places", label: "Places" },
  { key: "libraries", label: "Libraries" },
  { key: "disks", label: "Disks" },
]

function placeIcon(place: BrowsePlace) {
  if (place.network) return NetworkShareIcon
  if (place.group === "libraries") return LibraryIcon
  if (place.group === "disks") return DiskIcon
  if (place.path === "/" || place.path === "") return SystemIcon
  if (place.label === "Home") return HomeIcon
  if (place.label === "Recordings") return RecordIcon
  return FolderIcon
}

/** Desktop: the places down the left. */
function PlaceList({
  places,
  current,
  onOpen,
}: {
  places: BrowsePlace[]
  current: string | undefined
  onOpen: (path: string) => void
}) {
  return (
    <nav
      aria-label="Places"
      className="flex h-[min(32rem,60vh)] w-52 shrink-0 flex-col gap-2 overflow-y-auto"
    >
      {GROUPS.map((g) => {
        const list = places.filter((p) => p.group === g.key)
        if (list.length === 0) return null
        return (
          <div key={g.key} className="flex flex-col">
            <span className="px-2 pb-0.5 text-[0.625rem] font-medium text-muted-foreground">
              {g.label}
            </span>
            {list.map((p) => (
              <button
                key={`${g.key}:${p.path}`}
                type="button"
                title={p.path}
                onClick={() => onOpen(p.path)}
                className={cn(
                  "flex h-7 shrink-0 items-center gap-2 rounded-md px-2 text-left text-xs transition-colors outline-none hover:bg-muted focus-visible:ring-2 focus-visible:ring-ring",
                  current === p.path && "bg-muted font-medium"
                )}
              >
                <Icon
                  icon={placeIcon(p)}
                  className="size-3.5 shrink-0 text-muted-foreground"
                />
                <span className="truncate">{p.label}</span>
              </button>
            ))}
          </div>
        )
      })}
    </nav>
  )
}

/** Phones: the places in a select above the list. */
function PlaceSelect({
  places,
  current,
  onOpen,
}: {
  places: BrowsePlace[]
  current: string | undefined
  onOpen: (path: string) => void
}) {
  const value = places.some((p) => p.path === current) ? current : null
  return (
    <Select
      value={value ?? null}
      onValueChange={(v) => typeof v === "string" && onOpen(v)}
    >
      <SelectTrigger aria-label="Places" className="w-full">
        <SelectValue placeholder="Places">
          {(v: string | null) =>
            places.find((p) => p.path === v)?.label ?? "Places"
          }
        </SelectValue>
      </SelectTrigger>
      <SelectContent>
        {places.map((p) => (
          <SelectItem key={`${p.group}:${p.path}`} value={p.path}>
            {p.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )
}

/**
 * The folder's contents: a click selects, a double click (or a tap, or Enter) opens a folder or chooses a file.
 * Arrows move, Backspace goes up.
 */
function EntryList({
  entries,
  loading,
  error,
  empty,
  truncated,
  selected,
  onSelect,
  onActivate,
  onUp,
}: {
  entries: BrowseEntry[]
  loading: boolean
  error: string | null
  empty: string
  truncated: boolean
  selected: string | null
  onSelect: (path: string | null) => void
  onActivate: (entry: BrowseEntry) => void
  onUp: () => void
}) {
  const scroller = useRef<HTMLDivElement>(null)
  const touch = useRef(false)
  // eslint-disable-next-line react-hooks/incompatible-library -- TanStack Virtual returns fresh functions each render by design
  const virtualizer = useVirtualizer({
    count: entries.length,
    getScrollElement: () => scroller.current,
    estimateSize: () => ROW,
    overscan: 12,
  })
  const index = entries.findIndex((e) => e.path === selected)

  // A new folder starts at its top (or at the file asked for).
  useEffect(() => {
    if (index >= 0) virtualizer.scrollToIndex(index, { align: "auto" })
    else scroller.current?.scrollTo({ top: 0 })
    // Only when the listing changes, not on every selection.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [entries])

  const move = (by: number) => {
    if (entries.length === 0) return
    const next = Math.max(0, Math.min(entries.length - 1, index + by))
    onSelect(entries[next].path)
    virtualizer.scrollToIndex(next, { align: "auto" })
  }

  let body: ReactNode = null
  if (error) body = <p className="p-3 text-xs text-destructive">{error}</p>
  else if (entries.length === 0)
    body = loading ? (
      <div className="flex justify-center p-4">
        <Spinner />
      </div>
    ) : (
      <p className="p-3 text-xs text-muted-foreground">{empty}</p>
    )

  return (
    <div className="flex min-w-0 flex-col gap-1">
      <div
        ref={scroller}
        role="listbox"
        aria-label="Contents"
        tabIndex={0}
        onKeyDown={(e) => {
          if (e.key === "ArrowDown") move(1)
          else if (e.key === "ArrowUp") move(-1)
          else if (e.key === "Home") move(-entries.length)
          else if (e.key === "End") move(entries.length)
          else if (e.key === "Enter" && index >= 0) onActivate(entries[index])
          else if (e.key === "Backspace") onUp()
          else return
          e.preventDefault()
        }}
        className={cn(
          "relative h-[min(32rem,60vh)] overflow-y-auto rounded-md border outline-none focus-visible:ring-2 focus-visible:ring-ring",
          loading && entries.length > 0 && "opacity-60"
        )}
      >
        {body ?? (
          <div style={{ height: virtualizer.getTotalSize() }}>
            {virtualizer.getVirtualItems().map((row) => {
              const entry = entries[row.index]
              return (
                <div
                  key={entry.path}
                  role="option"
                  aria-selected={entry.path === selected}
                  data-testid="browse-entry"
                  onPointerDown={(e) => {
                    touch.current = e.pointerType !== "mouse"
                  }}
                  onClick={() => {
                    if (touch.current && entry.isFolder) onActivate(entry)
                    else onSelect(entry.path)
                  }}
                  onDoubleClick={() => onActivate(entry)}
                  className={cn(
                    "absolute inset-x-0 flex cursor-default items-center gap-2 px-2.5 text-xs transition-colors select-none hover:bg-muted/50",
                    entry.path === selected && "bg-muted hover:bg-muted"
                  )}
                  style={{ top: row.start, height: ROW }}
                >
                  <Icon
                    icon={entry.isFolder ? FolderIcon : FileIcon}
                    className="size-3.5 shrink-0 text-muted-foreground"
                  />
                  <span className="truncate">{entry.name}</span>
                  {entry.size != null && (
                    <span className="ml-auto shrink-0 text-muted-foreground tabular-nums">
                      {formatBytes(entry.size)}
                    </span>
                  )}
                </div>
              )
            })}
          </div>
        )}
      </div>
      {truncated && (
        <p className="text-[0.6875rem] text-muted-foreground">
          Showing the first 5,000.
        </p>
      )}
    </div>
  )
}
