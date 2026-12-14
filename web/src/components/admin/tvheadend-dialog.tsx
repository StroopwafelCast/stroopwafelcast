import { useEffect, useId, useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  ApiError,
  fetchClient,
  unwrap,
  type LivePlaylist,
  type SourceCheckResult,
} from "@/api/client"
import { ASK_ABOVE, GroupPicker } from "@/components/admin/group-picker"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"

/** "tvheadend 4.3-2897". */
export function serverSummary(server: { version: string }) {
  return `tvheadend ${server.version.replace(/~.*$/, "")}`
}

/**
 * Add or edit a tvheadend server: its address and, when it asks for one, a user's login (the password is never sent
 * back: left empty, the old one stays), checked as you type (its version, TV channels and their groups). Its channels
 * play converted like any MPEG-TS channel, and its guide comes with it.
 */
export function TvheadendDialog({
  open,
  onOpenChange,
  source,
  onSaved,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  source?: LivePlaylist
  onSaved: () => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>
            {source ? "Edit tvheadend server" : "Add tvheadend server"}
          </DialogTitle>
          <DialogDescription>
            Its TV channels, their tags as groups, and its guide.
          </DialogDescription>
        </DialogHeader>
        {open && <TvheadendForm source={source} onSaved={onSaved} />}
      </DialogContent>
    </Dialog>
  )
}

function TvheadendForm({
  source,
  onSaved,
}: {
  source?: LivePlaylist
  onSaved: () => void
}) {
  const id = useId()
  const [name, setName] = useState(source?.name ?? "")
  const [server, setServer] = useState(source?.location ?? "")
  const [username, setUsername] = useState(source?.username ?? "")
  const [password, setPassword] = useState("")
  const [maxStreams, setMaxStreams] = useState(
    source?.maxStreams ? String(source.maxStreams) : ""
  )
  const [refreshHours, setRefreshHours] = useState(
    String(source?.refreshHours ?? 24)
  )
  const [groups, setGroups] = useState<string[] | null>(
    source?.includedGroups ?? null
  )
  // The stored password belongs to the stored user name.
  const keepsPassword =
    !!source?.hasPassword && username.trim() === (source.username ?? "")

  const checkState = useTvheadendCheck(
    server,
    username,
    password,
    keepsPassword ? source?.id : undefined
  )
  const check = checkState === "checking" ? null : checkState
  const allGroups = check?.ok ? check.groups : (source?.groups ?? [])
  const total = allGroups.reduce((n, g) => n + g.channels, 0)
  const needsGroups = total > ASK_ABOVE && !groups?.length

  const save = useMutation({
    mutationFn: async () => {
      const body = {
        name,
        location: server,
        userAgent: null,
        referrer: null,
        refreshHours: Number(refreshHours),
        purpose: "Tv" as const,
        kind: "Tvheadend" as const,
        username: username.trim() || null,
        password: password || null,
        maxStreams: maxStreams.trim() ? Number(maxStreams) : null,
        includedGroups: groups,
      }
      if (source)
        await unwrap(
          fetchClient.PUT("/api/livetv/playlists/{id}", {
            params: { path: { id: source.id } },
            body,
          })
        )
      else await unwrap(fetchClient.POST("/api/livetv/playlists", { body }))
    },
    onSuccess: () => {
      toast.success(source ? "Saved" : "Server added; loading its channels…")
      onSaved()
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        if (!needsGroups) save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Field data-invalid={!!error?.fieldError("name") || undefined}>
          <FieldLabel htmlFor={`${id}-name`}>Name</FieldLabel>
          <Input
            id={`${id}-name`}
            value={name}
            onChange={(e) => setName(e.target.value)}
            placeholder="tvheadend"
            required
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
        <Field data-invalid={!!error?.fieldError("location") || undefined}>
          <FieldLabel htmlFor={`${id}-server`}>Server</FieldLabel>
          <Input
            id={`${id}-server`}
            value={server}
            onChange={(e) => setServer(e.target.value)}
            placeholder="http://tvheadend.example:9981"
            className="font-mono text-xs"
            spellCheck={false}
            required
          />
          <FieldError>{error?.fieldError("location")}</FieldError>
        </Field>
        <div className="grid grid-cols-2 gap-3">
          <Field data-invalid={!!error?.fieldError("username") || undefined}>
            <FieldLabel htmlFor={`${id}-user`}>Username</FieldLabel>
            <Input
              id={`${id}-user`}
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              autoComplete="off"
              autoCapitalize="none"
              autoCorrect="off"
              spellCheck={false}
              placeholder="None"
            />
            <FieldError>{error?.fieldError("username")}</FieldError>
          </Field>
          <Field data-invalid={!!error?.fieldError("password") || undefined}>
            <FieldLabel htmlFor={`${id}-password`}>Password</FieldLabel>
            <Input
              id={`${id}-password`}
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              autoComplete="new-password"
              placeholder={keepsPassword ? "Unchanged" : undefined}
              disabled={!username.trim()}
              required={!!username.trim() && !keepsPassword}
            />
            <FieldError>{error?.fieldError("password")}</FieldError>
          </Field>
        </div>
        {checkState === "checking" ? (
          <FieldDescription className="-mt-2 flex items-center gap-1.5">
            <Spinner className="size-3" /> Checking the server…
          </FieldDescription>
        ) : check?.ok ? (
          <FieldDescription className="-mt-2" data-testid="source-check">
            {check.server ? `${serverSummary(check.server)} · ` : ""}
            {check.channelCount.toLocaleString()} TV channels
            {check.groups.length > 0 &&
              ` in ${check.groups.length.toLocaleString()} groups`}
          </FieldDescription>
        ) : check && !check.ok ? (
          <FieldError className="-mt-2" data-testid="source-check">
            {check.error}
          </FieldError>
        ) : null}
        <GroupPicker
          groups={allGroups}
          value={groups}
          onChange={setGroups}
          newGroups={source?.newGroups}
          error={
            needsGroups && check?.ok
              ? "Pick the groups to import."
              : (error?.fieldError("includedGroups") ?? undefined)
          }
        />
        <div className="grid grid-cols-2 gap-3">
          <Field data-invalid={!!error?.fieldError("maxStreams") || undefined}>
            <FieldLabel htmlFor={`${id}-max`}>Channels at once</FieldLabel>
            <Input
              id={`${id}-max`}
              type="number"
              min={1}
              max={1000}
              value={maxStreams}
              onChange={(e) => setMaxStreams(e.target.value)}
              placeholder="No limit"
            />
            <FieldError>{error?.fieldError("maxStreams")}</FieldError>
          </Field>
          <Field
            data-invalid={!!error?.fieldError("refreshHours") || undefined}
          >
            <FieldLabel htmlFor={`${id}-hours`}>
              Refresh every (hours)
            </FieldLabel>
            <Input
              id={`${id}-hours`}
              type="number"
              min={1}
              max={168}
              value={refreshHours}
              onChange={(e) => setRefreshHours(e.target.value)}
            />
            <FieldError>{error?.fieldError("refreshHours")}</FieldError>
          </Field>
        </div>
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
        <div className="flex items-center justify-end gap-2">
          <DialogClose render={<Button type="button" variant="ghost" />}>
            Cancel
          </DialogClose>
          <Button type="submit" disabled={save.isPending || needsGroups}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            {source ? "Save" : "Add"}
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}

/** Checks the server as it's typed (after a pause): its version, TV channels and groups. */
function useTvheadendCheck(
  server: string,
  username: string,
  password: string,
  sourceId?: string
) {
  const [result, setResult] = useState<{
    key: string
    check: SourceCheckResult
  } | null>(null)
  const [checking, setChecking] = useState<string | null>(null)
  const value = server.trim()
  const user = username.trim()
  const complete =
    /^https?:\/\/[^/\s]+/i.test(value) &&
    (user.length === 0 || password.length > 0 || !!sourceId)
  const key = `${value}|${user}|${password}`
  useEffect(() => {
    if (!complete) return
    let cancelled = false
    const timer = window.setTimeout(async () => {
      setChecking(key)
      const { data } = await fetchClient.POST("/api/livetv/check-source", {
        body: {
          kind: "Tvheadend",
          location: value,
          userAgent: null,
          referrer: null,
          username: user || null,
          password: password || null,
          sourceId: sourceId ?? null,
        },
      })
      if (cancelled) return
      setChecking(null)
      if (data) setResult({ key, check: data })
    }, 800)
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [key, complete, value, user, password, sourceId])
  if (!complete) return null
  if (checking === key) return "checking" as const
  return result?.key === key ? result.check : null
}
