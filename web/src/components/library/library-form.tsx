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
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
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
  LibraryIcon,
  MetadataIcon,
  MoviesIcon,
  MusicIcon,
  SettingsIcon,
  ShowsIcon,
} from "@/lib/icons"
import { useIsMobile } from "@/hooks/use-mobile"
import { METADATA_LANGUAGES } from "@/lib/metadata-languages"
import { usePlatform } from "@/lib/use-platform"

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

type FormTab = "general" | "metadata" | "advanced"

const TABS = [
  { value: "general", label: "General", icon: LibraryIcon },
  { value: "metadata", label: "Metadata", icon: MetadataIcon },
  { value: "advanced", label: "Advanced", icon: SettingsIcon },
] as const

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
  // Adding: the server's default language (Administration → Metadata fetching) until one is picked.
  const defaults = $api.useQuery("get", "/api/admin/metadata", undefined, {
    enabled: !library,
  })
  const [pickedLanguage, setLanguage] = useState(library?.metadataLanguage)
  const language = pickedLanguage ?? defaults.data?.defaultLanguage ?? "en-US"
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
  const [fetchLyrics, setFetchLyrics] = useState(library?.fetchLyrics ?? true)
  const [measureLoudness, setMeasureLoudness] = useState(
    library?.measureLoudness ?? true
  )
  const [tab, setTab] = useState<FormTab>("general")
  const phone = useIsMobile()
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
                fetchLyrics,
                seekPreviews,
                findIntros,
                measureLoudness,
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
                fetchLyrics,
                seekPreviews,
                findIntros,
                measureLoudness,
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
    // A name or folder the server turned down is on General: show it there.
    onError: (e) => {
      const fields = e instanceof ApiError ? e.problem?.errors : undefined
      if (
        fields &&
        Object.keys(fields).some(
          (k) =>
            k === "name" || k.startsWith("paths") || k.startsWith("folders")
        )
      )
        setTab("general")
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  const switchRow = (
    id: string,
    checked: boolean,
    onChange: (v: boolean) => void,
    label: React.ReactNode,
    { testId, tip }: { testId?: string; tip?: React.ReactNode } = {}
  ) => (
    <Field orientation="horizontal">
      <Switch
        id={`${formId}-${id}`}
        checked={checked}
        onCheckedChange={onChange}
        data-testid={testId}
      />
      {tip ? (
        <Tooltip>
          <TooltipTrigger
            render={
              <FieldLabel htmlFor={`${formId}-${id}`} className="font-normal" />
            }
          >
            {label}
            <Icon icon={InfoIcon} className="size-3.5 text-muted-foreground" />
          </TooltipTrigger>
          <TooltipContent className="block">{tip}</TooltipContent>
        </Tooltip>
      ) : (
        <FieldLabel htmlFor={`${formId}-${id}`} className="font-normal">
          {label}
        </FieldLabel>
      )}
    </Field>
  )

  return (
    <form
      id={formId}
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
      className="flex flex-col gap-4"
    >
      {/* Like Administration: the tabs a column on the left, or a row on top on a phone. */}
      <Tabs
        value={tab}
        onValueChange={(v) => setTab(v as FormTab)}
        orientation={phone ? "horizontal" : "vertical"}
        className="gap-0 md:flex-row"
      >
        <div className="-mx-4 border-b px-4 md:mx-0 md:w-36 md:shrink-0 md:border-r md:border-b-0 md:px-0">
          <TabsList
            variant="line"
            className="h-9 w-full justify-start md:h-fit md:px-[3px]"
          >
            {TABS.map((t) => (
              <TabsTrigger key={t.value} value={t.value}>
                <Icon icon={t.icon} />
                {t.label}
              </TabsTrigger>
            ))}
          </TabsList>
        </div>
        {/* One height for every tab (from md up), so the dialog doesn't jump when switching. */}
        <div className="-mx-1 min-w-0 flex-1 px-1 pt-4 md:mx-0 md:h-[22rem] md:overflow-y-auto md:py-0.5 md:pr-1 md:pl-5">
          <TabsContent value="general">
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
                        (platform?.os === "windows"
                          ? WINDOWS_EXAMPLE
                          : USUAL_FOLDER)[type]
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
                              editRows((all) =>
                                all.filter((x) => x.key !== p.key)
                              )
                          : undefined
                      }
                    />
                  ))}
                </div>
                <FieldError>{error?.fieldError(fieldKey)}</FieldError>
                <div className="flex items-center justify-between gap-2">
                  <FieldDescription>
                    Absolute paths. StroopwafelCast only reads from these
                    folders.
                  </FieldDescription>
                  <Button
                    type="button"
                    variant="ghost"
                    size="sm"
                    onClick={() =>
                      editRows((all) => [
                        ...all,
                        {
                          key: Math.max(...all.map((x) => x.key)) + 1,
                          path: "",
                        },
                      ])
                    }
                  >
                    <Icon icon={AddIcon} data-icon="inline-start" />
                    Add folder
                  </Button>
                </div>
              </Field>
            </FieldGroup>
          </TabsContent>

          <TabsContent value="metadata">
            <FieldGroup className="gap-4">
              <Field>
                <FieldLabel>Metadata language</FieldLabel>
                <Select
                  items={METADATA_LANGUAGES}
                  value={language}
                  onValueChange={(v) => v && setLanguage(v as string)}
                >
                  <SelectTrigger className="w-48">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {METADATA_LANGUAGES.map((l) => (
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

              {type === "Music" ? (
                <>
                  {switchRow(
                    "fetch",
                    fetchFromInternet,
                    setFetchFromInternet,
                    "Fetch artist pictures and info (MusicBrainz, Wikipedia, Deezer)",
                    { testId: "library-fetch" }
                  )}
                  {switchRow(
                    "lyrics",
                    fetchLyrics,
                    setFetchLyrics,
                    "Fetch lyrics (LRCLIB)",
                    { testId: "library-lyrics" }
                  )}
                </>
              ) : (
                switchRow(
                  "fetch",
                  fetchFromInternet,
                  setFetchFromInternet,
                  "Fetch posters, descriptions and cast from TMDB",
                  { testId: "library-fetch" }
                )
              )}

              {type === "Movies" &&
                switchRow(
                  "collections",
                  autoCollections,
                  setAutoCollections,
                  "Automatically add to collection",
                  {
                    tip: "Puts each film in the collection TMDB says it belongs to (a film and its sequels). A collection shows once two of its films are here. Switched off, new films aren't added; the collections there are stay, and you can still add films by hand.",
                  }
                )}

              {editing &&
                type !== "Music" &&
                switchRow(
                  "local-art",
                  preferLocalArt,
                  setPreferLocalArt,
                  <>
                    Prefer artwork stored with the media (folder.jpg,
                    fanart.jpg) over TMDB&apos;s
                  </>
                )}
            </FieldGroup>
          </TabsContent>

          <TabsContent value="advanced">
            <FieldGroup className="gap-4">
              {switchRow(
                "watch",
                watchFolders,
                setWatchFolders,
                "Watch for library changes on supported filesystems",
                {
                  tip: "Not supported: network shares (SMB, NFS) and network folders mounted with gvfs, sshfs or rclone. Their server doesn't report files other computers copy onto it, so those libraries pick up new files at the scan every 6 hours, or with Scan now.",
                }
              )}

              {type !== "Music" &&
                switchRow(
                  "previews",
                  seekPreviews,
                  setSeekPreviews,
                  "Make seek bar thumbnails",
                  {
                    testId: "library-previews",
                    tip: "Small pictures of the video that show above the seek bar while you hover over it or drag it, so you can find a moment. They're made in the background, one video at a time.",
                  }
                )}

              {type === "Shows" &&
                switchRow(
                  "intros",
                  findIntros,
                  setFindIntros,
                  "Find intros and credits",
                  {
                    testId: "library-intros",
                    tip: "Finds where episodes' intros and end credits are, for Skip intro and for Up next when the credits start. This runs in the background, one season at a time.",
                  }
                )}

              {type === "Music" &&
                switchRow(
                  "loudness",
                  measureLoudness,
                  setMeasureLoudness,
                  "Measure loudness for auto-gain",
                  {
                    testId: "library-loudness",
                    tip: "Measures how loud each song is, so songs from different albums play about as loud. Songs with ReplayGain tags use those instead. This runs in the background, one song at a time.",
                  }
                )}
            </FieldGroup>
          </TabsContent>
        </div>
      </Tabs>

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
