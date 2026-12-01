import { useEffect, useId, useRef, useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { $api, fetchClient, unwrap, type Schemas } from "@/api/client"
import {
  importStatusQuery,
  PeopleStep,
  type ConnectResult,
  type Mapping,
} from "@/components/admin/import-shared"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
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

type PlexServer = Schemas["PlexServerChoice"]

/**
 * Plex in Administration → Import: "Sign in with Plex" (plex.tv's own page in a new window; StroopwafelCast never sees
 * the password, and the token stays on the server: this page only holds the sign-in's session), the server to import
 * from, then the people on it. Advanced: a server's address when it can't be found, or a pasted token instead.
 */
export function PlexFlow({
  session,
  onSession,
  onPreviewed,
}: {
  session: string | null
  onSession: (session: string | null) => void
  /** With the sign-in the preview used (null: a pasted token). */
  onPreviewed: (session: string | null) => void
}) {
  const queryClient = useQueryClient()
  const popup = useRef<Window | null>(null)
  const [authUrl, setAuthUrl] = useState<string | null>(null)
  const [pasting, setPasting] = useState(false)

  const status = $api.useQuery(
    "get",
    "/api/import/plex/signin/{session}",
    { params: { path: { session: session ?? "" } } },
    {
      enabled: !!session,
      retry: false,
      refetchInterval: (query) =>
        query.state.data?.state === "Waiting" ? 1000 : false,
    }
  )
  const state = session ? status.data?.state : undefined

  // The session ended on the server (the import was done, half an hour unused, a restart): sign in again.
  useEffect(() => {
    if (session && status.isError) onSession(null)
  }, [session, status.isError, onSession])

  // Signed in: the window plex.tv was in has done its job.
  useEffect(() => {
    if (state === "SignedIn" || state === "Expired") {
      popup.current?.close()
      popup.current = null
    }
  }, [state])

  const signIn = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/import/plex/signin", {
          body: {
            forwardUrl: `${window.location.origin}/plex-signed-in.html`,
          },
        })
      ),
    onSuccess: (start) => {
      setAuthUrl(start.authUrl)
      onSession(start.session)
      if (popup.current && !popup.current.closed)
        popup.current.location.href = start.authUrl
    },
    onError: () => {
      popup.current?.close()
      popup.current = null
    },
  })

  const signOut = useMutation({
    mutationFn: (id: string) =>
      fetchClient.DELETE("/api/import/plex/signin/{session}", {
        params: { path: { session: id } },
      }),
    onSettled: () => {
      onSession(null)
      setAuthUrl(null)
    },
  })

  const start = () => {
    // Opened in the click itself (a window opened after an await is blocked, on iPhones too), pointed at plex.tv
    // once the sign-in has started. plex.tv's page gets no handle on this one.
    const w = window.open("", "plex-sign-in", "popup,width=600,height=760")
    if (w) {
      try {
        w.opener = null
      } catch {
        // some browsers don't allow it; nothing depends on it
      }
    }
    popup.current = w
    signIn.mutate()
  }

  const preview =
    (body: Omit<Schemas["PlexPreviewRequest"], "users">) =>
    async (users: Mapping[]) => {
      const result = await unwrap(
        fetchClient.POST("/api/import/plex/preview", {
          body: { ...body, users },
        })
      )
      queryClient.setQueryData(importStatusQuery().queryKey, result)
      onPreviewed(body.session ?? null)
    }

  if (pasting)
    return (
      <TokenFlow
        onBack={() => setPasting(false)}
        preview={(address, token, ratingFavorites) =>
          preview({
            session: null,
            server: null,
            address,
            token,
            ratingFavorites,
          })
        }
      />
    )

  if (!session || !state || state === "Expired")
    return (
      <div className="flex max-w-xl flex-col gap-2">
        <div className="flex flex-wrap items-center gap-2">
          <Button
            size="sm"
            onClick={start}
            disabled={signIn.isPending || (!!session && status.isPending)}
          >
            {signIn.isPending && <Spinner data-icon="inline-start" />}
            Sign in with Plex
          </Button>
          <Button size="sm" variant="ghost" onClick={() => setPasting(true)}>
            Use a token instead
          </Button>
        </div>
        {state === "Expired" && (
          <p className="text-xs text-muted-foreground">
            The sign-in expired before anyone signed in. Try again.
          </p>
        )}
        {signIn.isError && <FieldError>{signIn.error.message}</FieldError>}
      </div>
    )

  if (state === "Waiting")
    return (
      <div className="flex max-w-xl flex-col gap-2" data-testid="plex-waiting">
        <p className="flex items-center gap-2 text-xs">
          <Spinner className="size-3.5" />
          Waiting for you to sign in at plex.tv…
        </p>
        {status.data?.error && <FieldError>{status.data.error}</FieldError>}
        <div className="flex gap-2">
          {authUrl && (
            <Button
              size="sm"
              variant="outline"
              render={<a href={authUrl} target="_blank" rel="noopener" />}
              nativeButton={false}
            >
              Open plex.tv
            </Button>
          )}
          <Button
            size="sm"
            variant="ghost"
            onClick={() => signOut.mutate(session)}
          >
            Cancel
          </Button>
        </div>
      </div>
    )

  return (
    <SignedIn
      key={session}
      session={session}
      account={status.data?.account ?? null}
      servers={status.data?.servers ?? []}
      error={status.data?.error ?? null}
      onSignOut={() => signOut.mutate(session)}
      preview={(server, address, ratingFavorites) =>
        preview({ session, server, address, token: null, ratingFavorites })
      }
    />
  )
}

function SignedIn({
  session,
  account,
  servers,
  error,
  onSignOut,
  preview,
}: {
  session: string
  account: string | null
  servers: PlexServer[]
  error: string | null
  onSignOut: () => void
  preview: (
    server: string,
    address: string | null,
    ratingFavorites: boolean
  ) => (users: Mapping[]) => Promise<void>
}) {
  const id = useId()
  const [picked, setPicked] = useState<string | null>(null)
  const [advanced, setAdvanced] = useState(false)
  const [address, setAddress] = useState("")
  const [connected, setConnected] = useState<ConnectResult | null>(null)
  const serverId =
    picked ?? (servers.find((s) => s.owned) ?? servers[0])?.id ?? null
  const server = servers.find((s) => s.id === serverId)

  const connect = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/import/plex/connect", {
          body: {
            session,
            server: serverId,
            address: address.trim() || null,
            token: null,
          },
        })
      ),
    onSuccess: (result) => {
      setConnected(result)
      if (!result.ok && result.error?.includes("Advanced")) setAdvanced(true)
    },
  })

  const items = servers.map((s) => ({ value: s.id, label: s.name }))
  return (
    <div className="flex flex-col gap-4">
      <form
        className="flex max-w-xl flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault()
          connect.mutate()
        }}
      >
        <p className="text-xs" data-testid="plex-account">
          Signed in to Plex as{" "}
          <span className="font-medium">{account ?? "you"}</span>
          <Button
            type="button"
            size="xs"
            variant="ghost"
            className="ml-1"
            onClick={onSignOut}
          >
            Sign out
          </Button>
        </p>
        <FieldGroup className="gap-3">
          <div className="grid gap-3 sm:grid-cols-[1fr_auto] sm:items-end">
            <Field>
              <FieldLabel htmlFor={`${id}-server`}>Server</FieldLabel>
              <Select
                items={items}
                value={serverId}
                onValueChange={(v) => {
                  setPicked(v)
                  setConnected(null)
                }}
              >
                <SelectTrigger id={`${id}-server`} size="sm" className="w-full">
                  <SelectValue placeholder="No servers" />
                </SelectTrigger>
                <SelectContent>
                  {servers.map((s) => (
                    <SelectItem key={s.id} value={s.id}>
                      {s.name}
                      <span className="text-muted-foreground">
                        {s.owned
                          ? " · yours"
                          : ` · shared by ${s.owner ?? "someone"}`}
                        {s.version ? ` · ${s.version}` : ""}
                        {s.online ? "" : " · offline"}
                      </span>
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            <Button
              type="submit"
              variant="outline"
              disabled={!serverId || connect.isPending}
            >
              {connect.isPending && <Spinner data-icon="inline-start" />}
              Connect
            </Button>
          </div>
          {server && !server.owned && (
            <FieldDescription>
              You don&apos;t own this server, so only your own history can be
              imported. Sign in as its owner to import everyone on it.
            </FieldDescription>
          )}
          {!servers.length && !error && (
            <FieldDescription>
              This Plex account doesn&apos;t reach any server.
            </FieldDescription>
          )}
          {advanced ? (
            <Field>
              <FieldLabel htmlFor={`${id}-address`}>Address</FieldLabel>
              <Input
                id={`${id}-address`}
                value={address}
                onChange={(e) => {
                  setAddress(e.target.value)
                  setConnected(null)
                }}
                placeholder="http://your-server:32400"
                className="font-mono text-xs"
                spellCheck={false}
              />
              <FieldDescription>
                Only needed when StroopwafelCast can&apos;t reach the server at
                the addresses Plex knows (from inside Docker, say).
              </FieldDescription>
            </Field>
          ) : (
            <Button
              type="button"
              size="xs"
              variant="ghost"
              className="self-start"
              onClick={() => setAdvanced(true)}
            >
              Advanced
            </Button>
          )}
          {error && <FieldError>{error}</FieldError>}
          {connected && !connected.ok && (
            <FieldError data-testid="import-connect">
              {connected.error}
            </FieldError>
          )}
          {connect.isError && (
            <FieldError>
              Couldn&apos;t ask the server here to connect.
            </FieldError>
          )}
        </FieldGroup>
      </form>
      {connected?.ok && serverId && (
        <PlexPeople
          server={connected}
          preview={(ratingFavorites) =>
            preview(serverId, address.trim() || null, ratingFavorites)
          }
        />
      )}
    </div>
  )
}

function TokenFlow({
  onBack,
  preview,
}: {
  onBack: () => void
  preview: (
    address: string,
    token: string,
    ratingFavorites: boolean
  ) => (users: Mapping[]) => Promise<void>
}) {
  const id = useId()
  const [address, setAddress] = useState("")
  const [token, setToken] = useState("")
  const [connected, setConnected] = useState<ConnectResult | null>(null)
  const connect = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/import/plex/connect", {
          body: { session: null, server: null, address, token },
        })
      ),
    onSuccess: setConnected,
  })
  return (
    <div className="flex flex-col gap-4">
      <form
        className="max-w-xl"
        onSubmit={(e) => {
          e.preventDefault()
          connect.mutate()
        }}
      >
        <FieldGroup className="gap-3">
          <div className="grid gap-3 sm:grid-cols-[1fr_1fr_auto] sm:items-end">
            <Field>
              <FieldLabel htmlFor={`${id}-address`}>Server</FieldLabel>
              <Input
                id={`${id}-address`}
                value={address}
                onChange={(e) => {
                  setAddress(e.target.value)
                  setConnected(null)
                }}
                placeholder="http://your-server:32400"
                className="font-mono text-xs"
                spellCheck={false}
                required
              />
            </Field>
            <Field>
              <FieldLabel htmlFor={`${id}-token`}>Plex token</FieldLabel>
              <Input
                id={`${id}-token`}
                type="password"
                value={token}
                onChange={(e) => {
                  setToken(e.target.value)
                  setConnected(null)
                }}
                autoComplete="off"
                className="font-mono text-xs"
                required
              />
            </Field>
            <Button
              type="submit"
              variant="outline"
              disabled={connect.isPending}
            >
              {connect.isPending && <Spinner data-icon="inline-start" />}
              Connect
            </Button>
          </div>
          <FieldDescription>
            Plex Web: an item&apos;s ⋯ → Get Info → View XML, the{" "}
            <span className="font-mono">X-Plex-Token</span> at the end of its
            address. Only the token&apos;s own history is imported; it&apos;s
            used for this import only and isn&apos;t kept.{" "}
            <Button
              type="button"
              size="xs"
              variant="link"
              className="h-auto p-0"
              onClick={onBack}
            >
              Sign in with Plex instead
            </Button>
          </FieldDescription>
          {connected && !connected.ok && (
            <FieldError data-testid="import-connect">
              {connected.error}
            </FieldError>
          )}
          {connect.isError && (
            <FieldError>
              Couldn&apos;t ask the server here to connect.
            </FieldError>
          )}
        </FieldGroup>
      </form>
      {connected?.ok && (
        <PlexPeople
          server={connected}
          preview={(ratingFavorites) =>
            preview(address, token, ratingFavorites)
          }
        />
      )}
    </div>
  )
}

/** The people step with Plex's own option: Plex has no favourites, only star ratings. */
function PlexPeople({
  server,
  preview,
}: {
  server: ConnectResult
  preview: (ratingFavorites: boolean) => (users: Mapping[]) => Promise<void>
}) {
  const [ratingFavorites, setRatingFavorites] = useState(false)
  const run = useMutation({
    mutationFn: (users: Mapping[]) => preview(ratingFavorites)(users),
  })
  return (
    <PeopleStep
      server={server}
      onPreview={(users) => run.mutate(users)}
      pending={run.isPending}
      error={run.error}
    >
      <label className="flex items-center gap-1.5 text-xs">
        <Checkbox
          checked={ratingFavorites}
          onCheckedChange={(v) => setRatingFavorites(!!v)}
        />
        Count a rating of 4 stars or more as a favourite
        <span className="text-muted-foreground">(Plex has no favourites)</span>
      </label>
    </PeopleStep>
  )
}
