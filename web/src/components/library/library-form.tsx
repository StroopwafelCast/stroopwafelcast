import { useEffect, useId, useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import {
  $api,
  fetchClient,
  unwrap,
  ApiError,
  type Library,
  type LibraryType,
} from "@/api/client"
import { BrowseButton } from "@/components/admin/folder-picker"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Spinner } from "@/components/ui/spinner"
import { Switch } from "@/components/ui/switch"
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group"
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip"
import {
  AddIcon,
  CheckIcon,
  CloseIcon,
  InfoIcon,
  MoviesIcon,
  MusicIcon,
  ShowsIcon,
} from "@/lib/icons"
import { usePlatform } from "@/lib/use-platform"

const LANGUAGES = [
  { value: "en-US", label: "English" },
  { value: "nl-NL", label: "Nederlands" },
  { value: "de-DE", label: "Deutsch" },
  { value: "fr-FR", label: "Français" },
  { value: "es-ES", label: "Español" },
]

/** Where compose.yaml and the install guides mount each kind of media (Docker; offered when it's there). */
const USUAL_FOLDER: Record<LibraryType, string> = {
  Movies: "/media/films",
  Shows: "/media/series",
  Recordings: "/config/recordings",
  Music: "/media/music",
}

/** On Windows only an example: there's no usual place. */
const WINDOWS_EXAMPLE: Record<LibraryType, string> = {
  Movies: "D:\\Films",
  Shows: "D:\\Series",
  Recordings: "D:\\Recordings",
  Music: "D:\\Music",
}

/** A folder row; existing folders keep their id so repointing them keeps their items. */
type PathState = { key: number; path: string; folderId?: string }

/** Add a library, or edit one when `library` is given (its type can't change). */
export function LibraryForm({
  library,
  onSaved,
  submitLabel = library ? "Save" : "Add library",
  secondaryAction,
}: {
  library?: Library
  onSaved: (library: Library) => void
  submitLabel?: string
  secondaryAction?: React.ReactNode
}) {
  const queryClient = useQueryClient()
  const formId = useId()
  const editing = !!library
  const [name, setName] = useState(library?.name ?? "")
  const [type, setType] = useState<LibraryType>(library?.type ?? "Movies")
  const [language, setLanguage] = useState(library?.metadataLanguage ?? "en-US")
  const [preferLocalArt, setPreferLocalArt] = useState(
    library?.preferLocalArt ?? true
  )
  const [watchFolders, setWatchFolders] = useState(
    library?.watchFolders ?? true
  )
  const [autoCollections, setAutoCollections] = useState(
    library?.autoCollections ?? true
  )
  const [fetchFromInternet, setFetchFromInternet] = useState(
    library?.fetchFromInternet ?? true
  )
  const [seekPreviews, setSeekPreviews] = useState(
    library?.seekPreviews ?? true
  )
  const [findIntros, setFindIntros] = useState(library?.findIntros ?? true)
  const [paths, setPaths] = useState<PathState[]>(
    library?.folders.map((f, i) => ({
      key: i,
      path: f.path,
      folderId: f.id,
    })) ?? [{ key: 0, path: "" }]
  )
  // Adding: until the folders are touched, the first one is the type's usual mount when it's there and free
  // (and follows the type).
  const [pathsTouched, setPathsTouched] = useState(editing)
  const platform = usePlatform()
  const usualFolder = useUsualFolder(
    pathsTouched || platform?.os !== "linux" ? undefined : type
  )
  const rows = pathsTouched ? paths : [{ key: 0, path: usualFolder ?? "" }]
  const editRows = (change: (all: PathState[]) => PathState[]) => {
    setPathsTouched(true)
    setPaths((all) => change(pathsTouched ? all : rows))
  }

  // What gets sent: trimmed, non-empty, de-duplicated (the server does the same),
  // so server errors keyed `paths[i]` / `folders[i]` index into this list, not into the rows.
  const submitted = rows
    .map((p) => ({ ...p, path: p.path.trim() }))
    .filter((p) => p.path)
    .filter((p, i, all) => all.findIndex((x) => x.path === p.path) === i)
  const submittedPaths = submitted.map((p) => p.path)
  const fieldKey = editing ? "folders" : "paths"

  const save = useMutation({
    mutationFn: () =>
      library
        ? unwrap(
            fetchClient.PUT("/api/libraries/{id}", {
              params: { path: { id: library.id } },
              body: {
                name: name.trim(),
                metadataLanguage: language,
                preferLocalArt,
                watchFolders,
                autoCollections,
                fetchFromInternet,
                seekPreviews,
                findIntros,
                folders: submitted.map((p) => ({
                  id: p.folderId ?? null,
                  path: p.path,
                })),
              },
            })
          )
        : unwrap(
            fetchClient.POST("/api/libraries", {
              body: {
                name: name.trim(),
                type,
                metadataLanguage: language,
                paths: submittedPaths,
                watchFolders,
                autoCollections,
                fetchFromInternet,
                seekPreviews,
                findIntros,
              },
            })
          ),
    onSuccess: (saved) => {
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/libraries"],
      })
      // Saving queues a scan: start polling progress right away.
      void queryClient.invalidateQueries({ queryKey: ["get", "/api/scans"] })
      onSaved(saved)
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  return (
    <form
      id={formId}
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Field>
          <FieldLabel>Content</FieldLabel>
          <ToggleGroup
            variant="outline"
            disabled={editing}
            value={[type]}
            onValueChange={(v: string[]) =>
              v[0] && setType(v[0] as LibraryType)
            }
          >
            <ToggleGroupItem value="Movies" className="px-3">
              <Icon icon={MoviesIcon} />
              Movies
            </ToggleGroupItem>
            <ToggleGroupItem value="Shows" className="px-3">
              <Icon icon={ShowsIcon} />
              TV shows
            </ToggleGroupItem>
            <ToggleGroupItem value="Music" className="px-3">
              <Icon icon={MusicIcon} />
              Music
            </ToggleGroupItem>
          </ToggleGroup>
        </Field>

        <Field data-invalid={!!error?.fieldError("name") || undefined}>
          <FieldLabel htmlFor={`${formId}-name`}>Name</FieldLabel>
          <Input
            id={`${formId}-name`}
            value={name}
            onChange={(e) => setName(e.target.value)}
            aria-invalid={!!error?.fieldError("name") || undefined}
            required
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>

        <Field>
          <FieldLabel>Folders</FieldLabel>
          <div className="flex flex-col gap-1.5">
            {rows.map((p) => (
              <PathInput
                key={p.key}
                value={p.path}
                placeholder={
                  (platform?.os === "windows" ? WINDOWS_EXAMPLE : USUAL_FOLDER)[
                    type
                  ]
                }
                serverError={error?.fieldError(
                  `${fieldKey}[${submittedPaths.indexOf(p.path.trim())}]`
                )}
                onChange={(path) =>
                  editRows((all) =>
                    all.map((x) => (x.key === p.key ? { ...x, path } : x))
                  )
                }
                onRemove={
                  rows.length > 1
                    ? () =>
                        editRows((all) => all.filter((x) => x.key !== p.key))
                    : undefined
                }
              />
            ))}
          </div>
          <FieldError>{error?.fieldError(fieldKey)}</FieldError>
          <div className="flex items-center justify-between gap-2">
            <FieldDescription>
              Absolute paths. StroopwafelCast only reads from these folders.
            </FieldDescription>
            <Button
              type="button"
              variant="ghost"
              size="sm"
              onClick={() =>
                editRows((all) => [
                  ...all,
                  { key: Math.max(...all.map((x) => x.key)) + 1, path: "" },
                ])
              }
            >
              <Icon icon={AddIcon} data-icon="inline-start" />
              Add folder
            </Button>
          </div>
        </Field>

        <Field>
          <FieldLabel>Metadata language</FieldLabel>
          <Select
            items={LANGUAGES}
            value={language}
            onValueChange={(v) => v && setLanguage(v as string)}
          >
            <SelectTrigger className="w-48">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {LANGUAGES.map((l) => (
                <SelectItem key={l.value} value={l.value}>
                  {l.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <FieldDescription>
            Missing descriptions fall back to English.
          </FieldDescription>
        </Field>

        <Field orientation="horizontal">
          <Switch
            id={`${formId}-fetch`}
            checked={fetchFromInternet}
            onCheckedChange={setFetchFromInternet}
            data-testid="library-fetch"
          />
          <FieldLabel htmlFor={`${formId}-fetch`} className="font-normal">
            {type === "Music"
              ? "Fetch artist pictures, info and lyrics (MusicBrainz, Wikipedia, Deezer, LRCLIB)"
              : "Fetch posters, descriptions and cast from TMDB"}
          </FieldLabel>
        </Field>

        <Field orientation="horizontal">
          <Switch
            id={`${formId}-watch`}
            checked={watchFolders}
            onCheckedChange={setWatchFolders}
          />
          <Tooltip>
            <TooltipTrigger
              render={
                <FieldLabel
                  htmlFor={`${formId}-watch`}
                  className="font-normal"
                />
              }
            >
              Watch for library changes on supported filesystems
              <Icon
                icon={InfoIcon}
                className="size-3.5 text-muted-foreground"
              />
            </TooltipTrigger>
            <TooltipContent className="block">
              Not supported: network shares (SMB, NFS) and network folders
              mounted with gvfs, sshfs or rclone. Their server doesn&apos;t
              report files other computers copy onto it, so those libraries pick
              up new files at the scan every 6 hours, or with Scan now.
            </TooltipContent>
          </Tooltip>
        </Field>

        {type === "Movies" && (
          <Field orientation="horizontal">
            <Switch
              id={`${formId}-collections`}
              checked={autoCollections}
              onCheckedChange={setAutoCollections}
            />
            <Tooltip>
              <TooltipTrigger
                render={
                  <FieldLabel
                    htmlFor={`${formId}-collections`}
                    className="font-normal"
                  />
                }
              >
                Automatically add to collection
                <Icon
                  icon={InfoIcon}
                  className="size-3.5 text-muted-foreground"
                />
              </TooltipTrigger>
              <TooltipContent className="block">
                Puts each film in the collection TMDB says it belongs to (a film
                and its sequels). A collection shows once two of its films are
                here. Switched off, new films aren&apos;t added; the collections
                there are stay, and you can still add films by hand.
              </TooltipContent>
            </Tooltip>
          </Field>
        )}

        {type !== "Music" && (
          <Field orientation="horizontal">
            <Switch
              id={`${formId}-previews`}
              checked={seekPreviews}
              onCheckedChange={setSeekPreviews}
              data-testid="library-previews"
            />
            <FieldLabel htmlFor={`${formId}-previews`} className="font-normal">
              Make seek bar thumbnails
            </FieldLabel>
          </Field>
        )}

        {type === "Shows" && (
          <Field orientation="horizontal">
            <Switch
              id={`${formId}-intros`}
              checked={findIntros}
              onCheckedChange={setFindIntros}
              data-testid="library-intros"
            />
            <FieldLabel htmlFor={`${formId}-intros`} className="font-normal">
              Find intros and credits
            </FieldLabel>
          </Field>
        )}

        {editing && type !== "Music" && (
          <Field orientation="horizontal">
            <Switch
              id={`${formId}-local-art`}
              checked={preferLocalArt}
              onCheckedChange={setPreferLocalArt}
            />
            <FieldLabel htmlFor={`${formId}-local-art`} className="font-normal">
              Prefer artwork stored with the media (folder.jpg, fanart.jpg) over
              TMDB&apos;s
            </FieldLabel>
          </Field>
        )}

        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}

        <div className="flex items-center justify-end gap-2">
          {secondaryAction}
          <Button type="submit" disabled={save.isPending}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            {submitLabel}
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}

/** `type`'s usual folder when it exists, isn't empty and no library uses it (or a folder around it). */
function useUsualFolder(type: LibraryType | undefined) {
  const folder = type ? USUAL_FOLDER[type] : ""
  const libraries = $api.useQuery("get", "/api/libraries", undefined, {
    enabled: !!folder,
  })
  const check = $api.useQuery(
    "post",
    "/api/libraries/validate-path",
    { body: { path: folder } },
    { enabled: !!folder }
  )
  if (!folder || !check.data?.isValid || !libraries.data) return undefined
  const inside = (a: string, b: string) =>
    a === b || a.startsWith(b.endsWith("/") ? b : `${b}/`)
  const taken = libraries.data.some((l) =>
    l.folders.some((f) => inside(f.path, folder) || inside(folder, f.path))
  )
  return taken ? undefined : folder
}

/** Path input with live (debounced) server-side validation. */
function PathInput({
  value,
  placeholder,
  onChange,
  onRemove,
  serverError,
}: {
  value: string
  placeholder: string
  onChange: (v: string) => void
  onRemove?: () => void
  serverError?: string
}) {
  const [check, setCheck] = useState<{
    path: string
    valid: boolean
    message: string
  } | null>(null)
  const [checking, setChecking] = useState(false)

  useEffect(() => {
    const path = value.trim()
    if (!path) return
    let cancelled = false
    const timer = setTimeout(async () => {
      setChecking(true)
      const { data } = await fetchClient.POST("/api/libraries/validate-path", {
        body: { path },
      })
      if (cancelled) return
      setChecking(false)
      if (data)
        setCheck({
          path,
          valid: data.isValid,
          message: data.isValid
            ? `${data.entryCount} item${data.entryCount === 1 ? "" : "s"}`
            : (data.error ?? "Invalid"),
        })
    }, 350)
    return () => {
      cancelled = true
      clearTimeout(timer)
    }
  }, [value])

  const current = check && check.path === value.trim() ? check : null
  const invalid = !!serverError || current?.valid === false

  return (
    <div className="flex flex-col gap-1">
      <div className="flex items-center gap-1.5">
        <Input
          value={value}
          onChange={(e) => onChange(e.target.value)}
          placeholder={placeholder}
          className="font-mono text-xs"
          aria-invalid={invalid || undefined}
          spellCheck={false}
        />
        <BrowseButton value={value} onPick={onChange} />
        {onRemove && (
          <Button
            type="button"
            variant="ghost"
            size="icon"
            onClick={onRemove}
            aria-label="Remove folder"
          >
            <Icon icon={CloseIcon} />
          </Button>
        )}
      </div>
      {value.trim() && (checking || current) && (
        <p
          className={`flex items-center gap-1 text-[0.6875rem] ${invalid ? "text-destructive" : "text-muted-foreground"}`}
        >
          {checking ? (
            <Spinner className="size-3" />
          ) : current?.valid ? (
            <Icon icon={CheckIcon} className="size-3 text-emerald-500" />
          ) : null}
          {checking ? "Checking…" : (serverError ?? current?.message)}
        </p>
      )}
    </div>
  )
}
