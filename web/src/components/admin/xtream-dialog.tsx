import { useEffect, useId, useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  ApiError,
  fetchClient,
  unwrap,
  type LivePlaylist,
  type SourceCheckResult,
  type XtreamAccount,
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
import { Switch } from "@/components/ui/switch"

/** "Active until 1 Mar 2027 · 2 connections", "Expired". */
export function accountSummary(account: XtreamAccount) {
  const parts: string[] = []
  const active = account.status.toLowerCase() === "active"
  parts.push(
    active && account.expiresAt
      ? `Active until ${new Date(account.expiresAt).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" })}`
      : account.status
  )
  if (account.maxConnections)
    parts.push(
      `${account.maxConnections} ${account.maxConnections === 1 ? "connection" : "connections"}`
    )
  return parts.join(" · ")
}

/** Days until an active account ends, when that's within a week. */
export function expiresSoon(account: XtreamAccount | null | undefined) {
  if (!account?.expiresAt || account.status.toLowerCase() !== "active")
    return null
  const days = Math.ceil(
    (Date.parse(account.expiresAt) - Date.now()) / 86_400_000
  )
  return days >= 0 && days <= 7 ? days : null
}

/**
 * Add or edit an Xtream Codes account: the server, username and password (the password is never sent back: left empty,
 * the old one stays), checked as you type (the account's status, its connections and channels). Pasting the provider's
 * M3U link (get.php?username=…&password=…) into the server fills the login in.
 */
export function XtreamDialog({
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
            {source ? "Edit Xtream account" : "Add Xtream account"}
          </DialogTitle>
          <DialogDescription>
            An IPTV subscription&apos;s Xtream Codes login: its channels, groups
            and guide come from the provider.
          </DialogDescription>
        </DialogHeader>
        {open && <XtreamForm source={source} onSaved={onSaved} />}
      </DialogContent>
    </Dialog>
  )
}

function XtreamForm({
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
  const [userAgent, setUserAgent] = useState(source?.userAgent ?? "")
  const [maxStreams, setMaxStreams] = useState(
    source?.maxStreams ? String(source.maxStreams) : ""
  )
  const [preferTs, setPreferTs] = useState(source?.preferTs ?? false)
  const [refreshHours, setRefreshHours] = useState(
    String(source?.refreshHours ?? 24)
  )
  const [groups, setGroups] = useState<string[] | null>(
    source?.includedGroups ?? null
  )

  // The provider's M3U link carries the login: take the server and the login from it.
  const pasteLink = (value: string) => {
    try {
      const url = new URL(value.trim())
      const user = url.searchParams.get("username")
      const pass = url.searchParams.get("password")
      if (user && pass) {
        setServer(url.origin)
        setUsername(user)
        setPassword(pass)
        return
      }
    } catch {
      // not a URL yet
    }
    setServer(value)
  }

  const checkState = useXtreamCheck(
    server,
    username,
    password,
    userAgent,
    source?.id
  )
  const check = checkState === "checking" ? null : checkState
  const allGroups = check?.ok ? check.groups : (source?.groups ?? [])
  const total = allGroups.reduce((n, g) => n + g.channels, 0)
  const needsGroups = total > ASK_ABOVE && !groups?.length
  const account = check?.account ?? source?.account ?? null

  const save = useMutation({
    mutationFn: async () => {
      const body = {
        name,
        location: server,
        userAgent,
        referrer: null,
        refreshHours: Number(refreshHours),
        purpose: "Tv" as const,
        kind: "Xtream" as const,
        username,
        password: password || null,
        preferTs,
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
      toast.success(source ? "Saved" : "Account added; loading its channels…")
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
            placeholder="My IPTV"
            required
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
        <Field data-invalid={!!error?.fieldError("location") || undefined}>
          <FieldLabel htmlFor={`${id}-server`}>Server</FieldLabel>
          <Input
            id={`${id}-server`}
            value={server}
            onChange={(e) => pasteLink(e.target.value)}
            placeholder="http://provider.example:8080"
            className="font-mono text-xs"
            spellCheck={false}
            required
          />
          <FieldDescription>
            Or paste the provider&apos;s M3U link: the login comes with it.
          </FieldDescription>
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
              required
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
              placeholder={source?.hasPassword ? "Unchanged" : undefined}
              required={!source?.hasPassword}
            />
            <FieldError>{error?.fieldError("password")}</FieldError>
          </Field>
        </div>
        {checkState === "checking" ? (
          <FieldDescription className="-mt-2 flex items-center gap-1.5">
            <Spinner className="size-3" /> Checking the account…
          </FieldDescription>
        ) : check?.ok && account ? (
          <FieldDescription className="-mt-2" data-testid="source-check">
            {accountSummary(account)} · {check.channelCount.toLocaleString()}{" "}
            channels in {check.groups.length.toLocaleString()} groups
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
              placeholder={
                account?.maxConnections
                  ? `${account.maxConnections} (the account's)`
                  : "The account's"
              }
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
        <Field orientation="horizontal">
          <Switch
            id={`${id}-ts`}
            checked={preferTs}
            onCheckedChange={setPreferTs}
          />
          <FieldLabel htmlFor={`${id}-ts`} className="font-normal">
            MPEG-TS links instead of HLS
          </FieldLabel>
        </Field>
        <Field data-invalid={!!error?.fieldError("userAgent") || undefined}>
          <FieldLabel htmlFor={`${id}-ua`}>User agent</FieldLabel>
          <Input
            id={`${id}-ua`}
            value={userAgent}
            onChange={(e) => setUserAgent(e.target.value)}
            placeholder="Optional: only if the provider asks for one"
          />
          <FieldError>{error?.fieldError("userAgent")}</FieldError>
        </Field>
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

/** Checks the account as it's typed (after a pause): its status, connections, channels and groups. */
function useXtreamCheck(
  server: string,
  username: string,
  password: string,
  userAgent: string,
  sourceId?: string
) {
  const [result, setResult] = useState<{
    key: string
    check: SourceCheckResult
  } | null>(null)
  const [checking, setChecking] = useState<string | null>(null)
  const value = server.trim()
  const complete =
    /^https?:\/\/[^/\s]+/i.test(value) &&
    username.trim().length > 0 &&
    (password.length > 0 || !!sourceId)
  const key = `${value}|${username}|${password}|${userAgent}`
  useEffect(() => {
    if (!complete) return
    let cancelled = false
    const timer = window.setTimeout(async () => {
      setChecking(key)
      const { data } = await fetchClient.POST("/api/livetv/check-source", {
        body: {
          kind: "Xtream",
          location: value,
          userAgent,
          referrer: null,
          username,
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
  }, [key, complete, value, username, password, userAgent, sourceId])
  if (!complete) return null
  if (checking === key) return "checking" as const
  return result?.key === key ? result.check : null
}
