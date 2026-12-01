import { useEffect, useId, useMemo, useState } from "react"
import {
  useMutation,
  useQueries,
  useQuery,
  useQueryClient,
  type QueryClient,
} from "@tanstack/react-query"
import { toast } from "sonner"
import {
  $api,
  ApiError,
  fetchClient,
  unwrap,
  type ImageRef,
} from "@/api/client"
import { itemsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import { Checkbox } from "@/components/ui/checkbox"
import {
  Command,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
} from "@/components/ui/command"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Button } from "@/components/ui/button"
import { Field, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { Textarea } from "@/components/ui/textarea"
import { PlaceholderArt } from "@/components/media/placeholder-art"
import { imageUrl } from "@/lib/images"
import { AddIcon } from "@/lib/icons"

/**
 * Admins' edits of collections: what changes shows everywhere (a film's page, the collection, the library's
 * Collections view, search, the picker).
 */
const COLLECTION_PATHS = [
  "/api/collections",
  "/api/collections/{id}",
  "/api/libraries/{id}/collections",
  "/api/items/{id}",
  "/api/search",
] as const

/**
 * Fetches what an edit changed. A collection that's gone (deleted, or not shown any more) is dropped from the cached
 * film pages and not asked for again: its page is being left, and asking would only answer 404.
 */
function invalidateCollections(queryClient: QueryClient, gone?: string) {
  if (gone)
    queryClient.setQueriesData(
      { queryKey: ["get", "/api/items/{id}"] },
      (data: unknown) =>
        data && typeof data === "object" && "collections" in data
          ? {
              ...data,
              collections: (
                data as { collections: { id: string }[] }
              ).collections.filter((c) => c.id !== gone),
            }
          : data
    )
  for (const path of COLLECTION_PATHS)
    void queryClient.invalidateQueries({
      queryKey: ["get", path],
      predicate: (q) =>
        !gone ||
        path !== "/api/collections/{id}" ||
        !JSON.stringify(q.queryKey).includes(gone),
    })
}

export function useCollectionEdits() {
  const queryClient = useQueryClient()
  const done = { onSettled: () => invalidateCollections(queryClient) }
  const failed = (what: string) => (e: unknown) =>
    toast.error(problemMessage(e, what))
  return {
    add: useMutation({
      mutationFn: ({ id, itemId }: { id: string; itemId: string }) =>
        unwrap(
          fetchClient.PUT("/api/collections/{id}/items/{itemId}", {
            params: { path: { id, itemId } },
          })
        ),
      onError: failed("Couldn't add the film"),
      ...done,
    }),
    /** Answers whether the collection is gone (then its page should be left). */
    remove: useMutation({
      mutationFn: ({ id, itemId }: { id: string; itemId: string }) =>
        unwrap(
          fetchClient.DELETE("/api/collections/{id}/items/{itemId}", {
            params: { path: { id, itemId } },
          })
        ),
      onError: failed("Couldn't take the film out"),
      onSettled: (result, _error, { id }) =>
        invalidateCollections(queryClient, result?.gone ? id : undefined),
    }),
    /** A collection of an admin's own, with its image when one was chosen. */
    create: useMutation({
      mutationFn: async ({
        name,
        overview = null,
        itemIds,
        image,
      }: {
        name: string
        overview?: string | null
        itemIds: string[]
        image?: File | null
      }) => {
        const made = await unwrap(
          fetchClient.POST("/api/collections", {
            body: { name, overview, itemIds },
          })
        )
        if (image) await uploadImage(made.id, image)
        return made
      },
      onError: failed("Couldn't make the collection"),
      ...done,
    }),
    /** Name, description and image (a new one, or `null` to go back to TMDB's / the first film's). */
    update: useMutation({
      mutationFn: async ({
        id,
        name,
        overview,
        image,
      }: {
        id: string
        name: string
        overview: string
        image?: File | null
      }) => {
        await unwrap(
          fetchClient.PUT("/api/collections/{id}", {
            params: { path: { id } },
            body: { name, overview },
          })
        )
        if (image) await uploadImage(id, image)
        else if (image === null)
          await unwrap(
            fetchClient.DELETE("/api/collections/{id}/image", {
              params: { path: { id } },
            })
          )
      },
      onError: failed("Couldn't save the collection"),
      ...done,
    }),
    /** Deleted (one an admin made) or emptied (a TMDB one): gone either way. */
    delete: useMutation({
      mutationFn: (id: string) =>
        unwrap(
          fetchClient.DELETE("/api/collections/{id}", {
            params: { path: { id } },
          })
        ),
      onError: failed("Couldn't delete the collection"),
      onSettled: (_result, error, id) =>
        invalidateCollections(queryClient, error ? undefined : id),
    }),
  }
}

/** Sends the picture as it is (the server checks and scales it); a refusal says why. */
async function uploadImage(id: string, file: File) {
  const response = await fetch(`/api/collections/${id}/image`, {
    method: "PUT",
    body: file,
    headers: {
      "Content-Type": file.type || "application/octet-stream",
      "X-StroopwafelCast-Request": "1",
    },
  })
  if (response.ok) return
  const problem = await response.json().catch(() => undefined)
  const error = new ApiError(response.status, problem)
  throw new Error(error.fieldError("image") ?? error.message)
}

/** A chosen picture shown before it's sent (its object URL let go of when it changes). */
function usePreview(file: File | null | undefined) {
  const url = useMemo(() => (file ? URL.createObjectURL(file) : null), [file])
  useEffect(
    () => () => {
      if (url) URL.revokeObjectURL(url)
    },
    [url]
  )
  return url
}

/**
 * Name, description and image, for a new collection and for editing one. `image`: a new file, `null` (taken away:
 * back to TMDB's or the first film's) or `undefined` (unchanged, `current` shows).
 */
function CollectionFields({
  name,
  setName,
  overview,
  setOverview,
  image,
  setImage,
  current,
  hint,
  error,
}: {
  name: string
  setName: (name: string) => void
  overview: string
  setOverview: (overview: string) => void
  image: File | null | undefined
  setImage: (image: File | null | undefined) => void
  current?: { poster: ImageRef | null; custom: boolean }
  hint?: string
  error?: string
}) {
  const id = useId()
  const preview = usePreview(image)
  const shown =
    image === null
      ? null
      : (preview ?? (current?.poster ? imageUrl(current.poster, 160) : null))
  const removable = image ? true : image === undefined && !!current?.custom
  return (
    <div className="flex gap-3">
      <div className="flex w-24 shrink-0 flex-col gap-1.5">
        <div className="aspect-2/3 w-full overflow-hidden rounded-md bg-muted ring-1 ring-foreground/10">
          {shown ? (
            <img src={shown} alt="" className="size-full object-cover" />
          ) : (
            <PlaceholderArt title={name || "?"} showTitle={false} />
          )}
        </div>
        <label className="cursor-pointer text-center text-[0.6875rem] text-muted-foreground hover:text-foreground">
          Choose image…
          <input
            type="file"
            accept="image/*"
            className="sr-only"
            data-testid="collection-image"
            onChange={(e) => setImage(e.target.files?.[0] ?? undefined)}
          />
        </label>
        {removable && (
          <button
            type="button"
            className="text-[0.6875rem] text-muted-foreground hover:text-foreground"
            onClick={() => setImage(image ? undefined : null)}
          >
            {image ? "Don't use it" : "Remove image"}
          </button>
        )}
      </div>
      <div className="flex min-w-0 flex-1 flex-col gap-3">
        <Field>
          <FieldLabel htmlFor={`${id}-name`}>Name</FieldLabel>
          <Input
            id={`${id}-name`}
            autoFocus
            value={name}
            maxLength={256}
            onChange={(e) => setName(e.target.value)}
          />
        </Field>
        <Field>
          <FieldLabel htmlFor={`${id}-overview`}>Description</FieldLabel>
          <Textarea
            id={`${id}-overview`}
            rows={4}
            value={overview}
            maxLength={4096}
            onChange={(e) => setOverview(e.target.value)}
          />
        </Field>
        {hint && (
          <p className="text-[0.6875rem] text-muted-foreground">{hint}</p>
        )}
        {error && <FieldError>{error}</FieldError>}
      </div>
    </div>
  )
}

/** An admin's edit of a collection's name, description and image. */
export function EditCollectionDialog({
  collection,
  open,
  onOpenChange,
}: {
  collection: {
    id: string
    name: string
    overview: string | null
    poster: ImageRef | null
    tmdbId: number | null
    customImage: boolean
  }
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        {open && (
          <EditForm
            collection={collection}
            onDone={() => onOpenChange(false)}
          />
        )}
      </DialogContent>
    </Dialog>
  )
}

function EditForm({
  collection: c,
  onDone,
}: {
  collection: Parameters<typeof EditCollectionDialog>[0]["collection"]
  onDone: () => void
}) {
  const [name, setName] = useState(c.name)
  const [overview, setOverview] = useState(c.overview ?? "")
  const [image, setImage] = useState<File | null | undefined>(undefined)
  const edits = useCollectionEdits()
  const tmdb = c.tmdbId != null
  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        edits.update.mutate(
          { id: c.id, name: name.trim(), overview: overview.trim(), image },
          { onSuccess: onDone }
        )
      }}
    >
      <DialogHeader>
        <DialogTitle>Edit collection</DialogTitle>
        <DialogDescription>Everyone sees it.</DialogDescription>
      </DialogHeader>
      <CollectionFields
        name={name}
        setName={setName}
        overview={overview}
        setOverview={setOverview}
        image={image}
        setImage={setImage}
        current={{ poster: c.poster, custom: c.customImage }}
        hint={
          tmdb
            ? "Leave the name or description empty for TMDB's. Without an image of your own, TMDB's poster shows."
            : "Without an image, the first film's poster shows."
        }
      />
      <div className="flex justify-end">
        <Button
          type="submit"
          disabled={edits.update.isPending || (!tmdb && !name.trim())}
        >
          {edits.update.isPending && <Spinner data-icon="inline-start" />}
          Save
        </Button>
      </div>
    </form>
  )
}

/**
 * A new collection of an admin's own: name, description, image, and the films of this library to put in (at least
 * one: a collection an admin made goes when its last film does). Opens it when made.
 */
export function NewCollectionDialog({
  libraryId,
  open,
  onOpenChange,
  onMade,
}: {
  libraryId: string
  open: boolean
  onOpenChange: (open: boolean) => void
  onMade: (id: string) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        {open && (
          <NewForm
            libraryId={libraryId}
            onMade={(id) => {
              onOpenChange(false)
              onMade(id)
            }}
          />
        )}
      </DialogContent>
    </Dialog>
  )
}

function NewForm({
  libraryId,
  onMade,
}: {
  libraryId: string
  onMade: (id: string) => void
}) {
  const [name, setName] = useState("")
  const [overview, setOverview] = useState("")
  const [image, setImage] = useState<File | null | undefined>(undefined)
  const [picked, setPicked] = useState<string[]>([])
  const films = useQuery(itemsQuery(libraryId, "title", "asc"))
  const edits = useCollectionEdits()
  const ready = !!name.trim() && picked.length > 0
  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        if (!ready) return
        edits.create.mutate(
          {
            name: name.trim(),
            overview: overview.trim() || null,
            itemIds: picked,
            image,
          },
          { onSuccess: (made) => onMade(made.id) }
        )
      }}
    >
      <DialogHeader>
        <DialogTitle>New collection</DialogTitle>
        <DialogDescription>
          Your own collection of films. Everyone sees it.
        </DialogDescription>
      </DialogHeader>
      <CollectionFields
        name={name}
        setName={setName}
        overview={overview}
        setOverview={setOverview}
        image={image}
        setImage={setImage}
        hint="Without an image, the first film's poster shows."
      />
      <Command
        className="rounded-md border p-0"
        data-testid="new-collection-films"
      >
        <CommandInput placeholder="Find a film to put in…" />
        <CommandList className="max-h-52">
          {films.isPending ? (
            <div className="flex justify-center p-4">
              <Spinner />
            </div>
          ) : (
            <>
              <CommandEmpty>No films found.</CommandEmpty>
              <CommandGroup>
                {(films.data ?? []).map((f) => {
                  const on = picked.includes(f.id)
                  return (
                    <CommandItem
                      key={f.id}
                      value={`${f.title} ${f.year ?? ""} ${f.id}`}
                      onSelect={() =>
                        setPicked((all) =>
                          on ? all.filter((x) => x !== f.id) : [...all, f.id]
                        )
                      }
                    >
                      <Checkbox
                        checked={on}
                        tabIndex={-1}
                        aria-hidden
                        className="pointer-events-none"
                      />
                      <span className="flex min-w-0 flex-1 items-center gap-2">
                        <span className="truncate">{f.title}</span>
                        {f.year && (
                          <span className="ml-auto shrink-0 text-[0.625rem] text-muted-foreground tabular-nums">
                            {f.year}
                          </span>
                        )}
                      </span>
                    </CommandItem>
                  )
                })}
              </CommandGroup>
            </>
          )}
        </CommandList>
      </Command>
      <div className="flex items-center justify-end gap-3">
        <span className="text-xs text-muted-foreground tabular-nums">
          {picked.length === 0
            ? "Pick at least one film"
            : `${picked.length} ${picked.length === 1 ? "film" : "films"}`}
        </span>
        <Button type="submit" disabled={!ready || edits.create.isPending}>
          {edits.create.isPending && <Spinner data-icon="inline-start" />}
          Make collection
        </Button>
      </div>
    </form>
  )
}

/**
 * Which collections a film is in, for admins: tick to put it in or take it out; type a name that isn't there to make a
 * new collection with it. Lists every collection, also TMDB ones with a single film here (they don't show yet).
 */
export function CollectionsDialog({
  item,
  open,
  onOpenChange,
}: {
  item: { id: string; title: string }
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="gap-3 sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Collections</DialogTitle>
          <DialogDescription>
            The collections {item.title} is in. Everyone sees them.
          </DialogDescription>
        </DialogHeader>
        {/* Mounted only while open, so every open asks again. */}
        {open && <CollectionPicker itemId={item.id} />}
      </DialogContent>
    </Dialog>
  )
}

function CollectionPicker({ itemId }: { itemId: string }) {
  const [text, setText] = useState("")
  const options = $api.useQuery("get", "/api/collections", {
    params: { query: { itemId } },
  })
  const edits = useCollectionEdits()
  const name = text.trim()
  const exists = (options.data ?? []).some(
    (o) => o.name.toLowerCase() === name.toLowerCase()
  )
  return (
    <Command className="rounded-md border p-0" data-testid="collection-picker">
      <CommandInput
        value={text}
        onValueChange={setText}
        placeholder="Find or name a collection…"
      />
      <CommandList className="max-h-72">
        {options.isPending ? (
          <div className="flex justify-center p-4">
            <Spinner />
          </div>
        ) : (
          <>
            <CommandEmpty>No collections yet.</CommandEmpty>
            {name && !exists && (
              <CommandGroup forceMount>
                <CommandItem
                  forceMount
                  value={`new ${name}`}
                  onSelect={() => {
                    edits.create.mutate({ name, itemIds: [itemId] })
                    setText("")
                  }}
                >
                  <Icon icon={AddIcon} />
                  New collection “{name}”
                </CommandItem>
              </CommandGroup>
            )}
            <CommandGroup>
              {options.data?.map((o) => (
                <CommandItem
                  key={o.id}
                  value={`${o.name} ${o.id}`}
                  onSelect={() =>
                    (o.contains ? edits.remove : edits.add).mutate({
                      id: o.id,
                      itemId,
                    })
                  }
                >
                  <Checkbox
                    checked={o.contains}
                    tabIndex={-1}
                    aria-hidden
                    className="pointer-events-none"
                  />
                  {/* One box: the item's own (hidden) tick also pushes right. */}
                  <span className="flex min-w-0 flex-1 items-center gap-2">
                    <span className="truncate">{o.name}</span>
                    <span className="ml-auto shrink-0 text-[0.625rem] text-muted-foreground tabular-nums">
                      {o.count} {o.count === 1 ? "film" : "films"}
                      {o.custom ? "" : " · TMDB"}
                    </span>
                  </span>
                </CommandItem>
              ))}
            </CommandGroup>
          </>
        )}
      </CommandList>
    </Command>
  )
}

/** Picks films to put in a collection, from every movie library (typed to filter). */
export function AddFilmsDialog({
  collection,
  inIt,
  open,
  onOpenChange,
}: {
  collection: { id: string; name: string }
  /** The films already in it. */
  inIt: string[]
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="gap-3 sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Add films</DialogTitle>
          <DialogDescription>To {collection.name}.</DialogDescription>
        </DialogHeader>
        {open && <FilmPicker collectionId={collection.id} inIt={inIt} />}
      </DialogContent>
    </Dialog>
  )
}

function FilmPicker({
  collectionId,
  inIt,
}: {
  collectionId: string
  inIt: string[]
}) {
  const libraries = useQuery($api.queryOptions("get", "/api/libraries"))
  const movieLibraries = (libraries.data ?? []).filter(
    (l) => l.type === "Movies"
  )
  const lists = useQueries({
    queries: movieLibraries.map((l) => itemsQuery(l.id, "title", "asc")),
  })
  const films = lists.flatMap((q) => q.data ?? [])
  const edits = useCollectionEdits()
  const pending = libraries.isPending || lists.some((q) => q.isPending)
  return (
    <Command className="rounded-md border p-0" data-testid="film-picker">
      <CommandInput placeholder="Find a film…" autoFocus />
      <CommandList className="max-h-80">
        {pending ? (
          <div className="flex justify-center p-4">
            <Spinner />
          </div>
        ) : (
          <>
            <CommandEmpty>No films found.</CommandEmpty>
            <CommandGroup>
              {films.map((f) => {
                const added = inIt.includes(f.id)
                return (
                  <CommandItem
                    key={f.id}
                    value={`${f.title} ${f.year ?? ""} ${f.id}`}
                    disabled={added}
                    data-checked={added}
                    onSelect={() =>
                      edits.add.mutate({ id: collectionId, itemId: f.id })
                    }
                  >
                    <span className="truncate">{f.title}</span>
                    {f.year && (
                      <span className="text-[0.625rem] text-muted-foreground tabular-nums">
                        {f.year}
                      </span>
                    )}
                  </CommandItem>
                )
              })}
            </CommandGroup>
          </>
        )}
      </CommandList>
    </Command>
  )
}
