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
import {
  LibraryAdvancedOptions,
  LibraryMetadataOptions,
} from "@/components/library/library-options"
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
import { Spinner } from "@/components/ui/spinner"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group"
import {
  AddIcon,
  CheckIcon,
  CloseIcon,
  LibraryIcon,
  MetadataIcon,
  MoviesIcon,
  MusicIcon,
  SettingsIcon,
  ShowsIcon,
} from "@/lib/icons"
import { useIsMobile } from "@/hooks/use-mobile"
import {
  DEFAULT_LIBRARY_OPTIONS,
  libraryOptionsOf,
} from "@/lib/library-options"
import { mediaFoldersFor } from "@/lib/media-folders"
import { usePlatform } from "@/lib/use-platform"

/** Outside a container only examples: there's no usual place. */
const WINDOWS_EXAMPLE: Record<LibraryType, string> = {
  Movies: "D:\\Movies",
  Shows: "D:\\Shows",
  Recordings: "D:\\Recordings",
  Music: "D:\\Music",
}

const LINUX_EXAMPLE: Record<LibraryType, string> = {
  Movies: "/home/you/Movies",
  Shows: "/home/you/Shows",
  Recordings: "/home/you/Recordings",
  Music: "/home/you/Music",
}

/**
 * What an empty folder field shows: a path as this server writes them. Not in a container: useUsualFolder found nothing
 * there, and a path in /media that doesn't exist looks like it's filled in.
 */
export function useFolderExample(type: LibraryType) {
  const platform = usePlatform()
  if (!platform) return ""
  if (platform.container) return "Choose a folder"
  return (platform.os === "windows" ? WINDOWS_EXAMPLE : LINUX_EXAMPLE)[type]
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
  const [options, setOptions] = useState(
    library ? libraryOptionsOf(library) : DEFAULT_LIBRARY_OPTIONS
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
  const usualFolder = useUsualFolder(pathsTouched ? undefined : type)
  const folderExample = useFolderExample(type)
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
                ...options,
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
                paths: submittedPaths,
                ...options,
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
                      placeholder={folderExample}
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
              <LibraryMetadataOptions
                type={type}
                options={options}
                onChange={setOptions}
              />
            </FieldGroup>
          </TabsContent>

          <TabsContent value="advanced">
            <FieldGroup className="gap-4">
              <LibraryAdvancedOptions
                type={type}
                options={options}
                onChange={setOptions}
              />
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

/**
 * In a container, the folder in /media that's named like `type` (mediaFoldersFor), when it isn't empty and no library
 * uses it (or a folder around it).
 */
export function useUsualFolder(type: LibraryType | undefined) {
  const container = usePlatform()?.container
  const enabled = !!type && !!container
  const places = $api.useQuery("get", "/api/system/places", undefined, {
    enabled,
  })
  const libraries = $api.useQuery("get", "/api/libraries", undefined, {
    enabled,
  })
  const inside = (a: string, b: string) =>
    a === b || a.startsWith(b.endsWith("/") ? b : `${b}/`)
  const taken = (folder: string) =>
    libraries.data?.some((l) =>
      l.folders.some((f) => inside(f.path, folder) || inside(folder, f.path))
    )
  const folder =
    enabled && places.data && libraries.data
      ? mediaFoldersFor(
          type,
          places.data.map((p) => p.path)
        ).find((f) => !taken(f))
      : undefined
  const check = $api.useQuery(
    "post",
    "/api/libraries/validate-path",
    { body: { path: folder ?? "" } },
    { enabled: !!folder }
  )
  return folder && check.data?.isValid ? folder : undefined
}

/** Path input with live (debounced) server-side validation. `near`: while it's empty, Browse opens next to this folder. */
export function PathInput({
  value,
  near,
  placeholder,
  onChange,
  onRemove,
  serverError,
}: {
  value: string
  near?: string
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
          aria-label="Folder"
          className="font-mono text-xs"
          aria-invalid={invalid || undefined}
          spellCheck={false}
        />
        <BrowseButton value={value} near={near} forMedia onPick={onChange} />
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
          ) : current && !invalid ? (
            <Icon icon={CheckIcon} className="size-3 text-emerald-500" />
          ) : null}
          {checking ? "Checking…" : (serverError ?? current?.message)}
        </p>
      )}
    </div>
  )
}
