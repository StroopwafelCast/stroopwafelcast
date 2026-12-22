import { useId, useState, type ReactNode } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { navigationQuery } from "@/api/queries"
import { CopyText } from "@/components/copy-text"
import { Icon } from "@/components/icon"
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
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Field, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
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
import { UserAvatar } from "@/components/user-avatar"
import { formatBytes, formatRelative } from "@/lib/format"
import { CheckIcon } from "@/lib/icons"

type Settings = Schemas["MusicSettingsDto"]
type AppUser = Schemas["MusicAppUser"]
type Metadata = Schemas["MetadataSettingsDto"]

const settingsQuery = $api.queryOptions("get", "/api/admin/music")
const appsQuery = $api.queryOptions("get", "/api/admin/music/apps")
const metadataQuery = $api.queryOptions("get", "/api/admin/metadata")

/**
 * Administration → Music: music apps (the Subsonic API) and who uses them, where lyrics come from, ListenBrainz, and
 * the space for converted songs. Everything is saved as it's picked, but for the LRCLIB address.
 */
export function MusicPanel() {
  const settings = useQuery(settingsQuery)
  const metadata = useQuery(metadataQuery)
  if (settings.isPending || metadata.isPending)
    return (
      <div className="flex flex-col gap-3 p-4">
        <Skeleton className="h-5 w-56" />
        <Skeleton className="h-24 w-full max-w-4xl" />
      </div>
    )
  if (!settings.data || !metadata.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        The music settings couldn&apos;t be loaded.
      </p>
    )
  return (
    <div className="flex flex-col gap-6 p-4">
      <MusicApps settings={settings.data} />
      <Lyrics settings={metadata.data} />
      <PlayHistory settings={settings.data} />
      <Conversions settings={settings.data} />
    </div>
  )
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="flex max-w-4xl flex-col gap-3">
      <h3 className="text-xs font-medium">{title}</h3>
      {children}
    </section>
  )
}

function useSaveSettings() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (body: Schemas["SaveMusicSettingsRequest"]) =>
      unwrap(fetchClient.PUT("/api/admin/music", { body })),
    onSuccess: (saved) => {
      queryClient.setQueryData(settingsQuery.queryKey, saved)
      // Account… offers Subsonic API and ListenBrainz only while they are allowed.
      void queryClient.invalidateQueries({
        queryKey: navigationQuery().queryKey,
      })
    },
    onError: (error) => toast.error(error.message),
  })
}

function MusicApps({ settings }: { settings: Settings }) {
  const id = useId()
  const save = useSaveSettings()
  const on = save.isPending
    ? (save.variables.musicApps ?? settings.musicApps)
    : settings.musicApps
  return (
    <Section title="Music apps">
      <Field orientation="horizontal" className="w-fit">
        <Switch
          id={id}
          checked={on}
          disabled={save.isPending}
          onCheckedChange={(musicApps) => save.mutate({ musicApps })}
        />
        <FieldLabel htmlFor={id} className="font-normal">
          Subsonic API
        </FieldLabel>
        {on && (
          <Badge
            variant="outline"
            className="border-emerald-500/30 text-emerald-600 dark:text-emerald-400"
          >
            <Icon icon={CheckIcon} />
            Enabled
          </Badge>
        )}
      </Field>
      {on && (
        <div className="max-w-sm">
          <CopyText label="Server" value={window.location.origin} />
        </div>
      )}
      <AppUsers />
    </Section>
  )
}

/** The people with an app password: turning one off signs their apps out. */
function AppUsers() {
  const queryClient = useQueryClient()
  const users = useQuery({ ...appsQuery, refetchInterval: 30_000 })
  // Kept while the dialog closes, so its text stays.
  const [asked, setAsked] = useState<{ user: AppUser; open: boolean }>()
  const close = () => setAsked((a) => a && { ...a, open: false })
  const turnOff = useMutation({
    mutationFn: (user: AppUser) =>
      unwrap(
        fetchClient.DELETE("/api/admin/music/apps/{userId}", {
          params: { path: { userId: user.id } },
        })
      ),
    onError: (error) => toast.error(error.message),
    onSettled: () => {
      close()
      void queryClient.invalidateQueries({ queryKey: appsQuery.queryKey })
      // It may be one's own.
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/auth/me/app-password"],
      })
    },
  })
  if (users.isPending) return <Skeleton className="h-16 w-full" />
  if (!users.data)
    return (
      <p className="text-xs text-muted-foreground">
        The people with an app password couldn&apos;t be loaded.
      </p>
    )
  if (users.data.length === 0)
    return (
      <p className="text-xs text-muted-foreground">
        Nobody has an app password yet.
      </p>
    )
  return (
    <>
      <div className="rounded-md border" data-testid="music-app-users">
        <Table className="table-fixed">
          <TableHeader>
            <TableRow>
              <TableHead>Name</TableHead>
              <TableHead>App</TableHead>
              <TableHead className="w-32 max-sm:hidden">Last used</TableHead>
              <TableHead className="w-20" />
            </TableRow>
          </TableHeader>
          <TableBody>
            {users.data.map((u) => {
              const used = u.lastUsedAt ? formatRelative(u.lastUsedAt) : "Never"
              return (
                <TableRow key={u.id}>
                  <TableCell className="font-medium">
                    <span className="flex items-center gap-2">
                      <UserAvatar user={u} />
                      <span className="truncate">{u.displayName}</span>
                    </span>
                  </TableCell>
                  <TableCell>
                    <div className="truncate" title={u.app ?? undefined}>
                      {u.app}
                    </div>
                    {/* A phone has no room for the column. */}
                    <div className="text-muted-foreground sm:hidden">
                      {u.lastUsedAt ? used : "Never used"}
                    </div>
                  </TableCell>
                  <TableCell className="text-muted-foreground max-sm:hidden">
                    {used}
                  </TableCell>
                  <TableCell className="py-0.5 text-right">
                    <Button
                      variant="outline"
                      size="sm"
                      aria-label={`Turn off for ${u.displayName}`}
                      onClick={() => setAsked({ user: u, open: true })}
                    >
                      Turn off
                    </Button>
                  </TableCell>
                </TableRow>
              )
            })}
          </TableBody>
        </Table>
      </div>
      <AlertDialog
        open={!!asked?.open}
        onOpenChange={(open) => !open && !turnOff.isPending && close()}
      >
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              Turn off for {asked?.user.displayName}?
            </AlertDialogTitle>
            <AlertDialogDescription>
              Their music apps are signed out and need a new app password.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={turnOff.isPending}>
              Cancel
            </AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={turnOff.isPending}
              onClick={() => asked && turnOff.mutate(asked.user)}
            >
              {turnOff.isPending && <Spinner data-icon="inline-start" />}
              Turn off
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </>
  )
}

/** Kept with the metadata settings on the server. */
function Lyrics({ settings }: { settings: Metadata }) {
  const id = useId()
  const queryClient = useQueryClient()
  const [own, setOwn] = useState(settings.lrclibUrl != null)
  const [address, setAddress] = useState(settings.lrclibUrl ?? "")
  const save = useMutation({
    mutationFn: (change: Partial<Metadata>) =>
      unwrap(
        fetchClient.PUT("/api/admin/metadata", {
          body: { ...settings, ...change },
        })
      ),
    onSuccess: (saved, change) => {
      queryClient.setQueryData(metadataQuery.queryKey, saved)
      if (!change.lrclibUrl) return
      // lrclib.net itself comes back as none.
      setAddress(saved.lrclibUrl ?? "")
      setOwn(saved.lrclibUrl != null)
      toast.success("LRCLIB server saved")
    },
    onError: (error) => {
      if (!(error instanceof ApiError && error.fieldError("lrclibUrl")))
        toast.error(error.message)
    },
  })
  const lyrics =
    (save.isPending ? save.variables.lyrics : null) ?? settings.lyrics
  const error =
    save.error instanceof ApiError
      ? save.error.fieldError("lrclibUrl")
      : undefined
  const changed = address.trim() !== (settings.lrclibUrl ?? "")
  return (
    <Section title="Lyrics">
      <Field orientation="horizontal" className="w-fit">
        <Switch
          id={`${id}-lyrics`}
          checked={lyrics}
          disabled={save.isPending}
          onCheckedChange={(on) => save.mutate({ lyrics: on })}
        />
        <FieldLabel htmlFor={`${id}-lyrics`} className="font-normal">
          Look up lyrics on LRCLIB
        </FieldLabel>
      </Field>
      <Field
        orientation="horizontal"
        className="w-fit"
        data-disabled={!lyrics || undefined}
      >
        <Switch
          id={`${id}-own`}
          checked={own}
          disabled={!lyrics || save.isPending}
          onCheckedChange={(on) => {
            setOwn(on)
            save.reset()
            if (!on && settings.lrclibUrl) save.mutate({ lrclibUrl: null })
          }}
        />
        <FieldLabel htmlFor={`${id}-own`} className="font-normal">
          Use my own LRCLIB server
        </FieldLabel>
      </Field>
      {lyrics && own && (
        <form
          className="max-w-md"
          onSubmit={(e) => {
            e.preventDefault()
            save.mutate({ lrclibUrl: address.trim() })
          }}
        >
          <Field data-invalid={!!error || undefined}>
            <FieldLabel htmlFor={`${id}-address`}>LRCLIB server</FieldLabel>
            <div className="flex gap-2">
              <Input
                id={`${id}-address`}
                value={address}
                onChange={(e) => setAddress(e.target.value)}
                autoComplete="off"
                autoCapitalize="none"
                spellCheck={false}
                className="min-w-0 flex-1 font-mono"
                aria-invalid={!!error || undefined}
              />
              <Button
                type="submit"
                variant="outline"
                disabled={!address.trim() || !changed || save.isPending}
              >
                {save.isPending && <Spinner data-icon="inline-start" />}
                Save
              </Button>
            </div>
            <FieldError>{error}</FieldError>
          </Field>
        </form>
      )}
    </Section>
  )
}

/** People connect their own account in Account…. */
function PlayHistory({ settings }: { settings: Settings }) {
  const id = useId()
  const save = useSaveSettings()
  return (
    <Section title="Play history">
      <Field orientation="horizontal" className="w-fit">
        <Switch
          id={id}
          checked={
            (save.isPending ? save.variables.listenBrainz : null) ??
            settings.listenBrainz
          }
          disabled={save.isPending}
          onCheckedChange={(listenBrainz) => save.mutate({ listenBrainz })}
        />
        <FieldLabel htmlFor={id} className="font-normal">
          Let people connect ListenBrainz
        </FieldLabel>
      </Field>
    </Section>
  )
}

const SIZES = [1, 2, 5, 10, 20, 50, 100]

/** Copies of songs in formats or bitrates a browser or app asked for. */
function Conversions({ settings }: { settings: Settings }) {
  const id = useId()
  const queryClient = useQueryClient()
  const save = useSaveSettings()
  const clear = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/system/caches/{key}/clear", {
          params: { path: { key: "music" } },
        })
      ),
    onSuccess: (result) => {
      toast.success(`Freed ${formatBytes(result.freedBytes)}`)
      void queryClient.invalidateQueries({ queryKey: settingsQuery.queryKey })
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/storage"],
      })
    },
    onError: (error) => toast.error(error.message),
  })
  const size =
    (save.isPending ? save.variables.conversionGigabytes : null) ??
    settings.conversionGigabytes
  const sizes = [...new Set([...SIZES, size])]
    .sort((a, b) => a - b)
    .map((gb) => ({ value: gb, label: `${gb} GB` }))
  return (
    <Section title="Converted songs">
      <Field className="w-fit">
        <FieldLabel htmlFor={id}>Maximum space</FieldLabel>
        <div className="flex items-center gap-2">
          <Select
            items={sizes}
            value={size}
            disabled={save.isPending}
            onValueChange={(gb) =>
              gb != null && save.mutate({ conversionGigabytes: gb as number })
            }
          >
            <SelectTrigger id={id} className="w-28">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {sizes.map((s) => (
                <SelectItem key={s.value} value={s.value}>
                  {s.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <span className="text-xs text-muted-foreground tabular-nums">
            {formatBytes(settings.conversionBytes)} used
          </span>
          <Button
            variant="outline"
            disabled={settings.conversionBytes === 0 || clear.isPending}
            onClick={() => clear.mutate()}
          >
            {clear.isPending && <Spinner data-icon="inline-start" />}
            Clear
          </Button>
        </div>
      </Field>
    </Section>
  )
}
