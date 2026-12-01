import { useEffect, useId, useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { $api, fetchClient, unwrap, type Schemas } from "@/api/client"
import {
  importStatusQuery,
  PeopleStep,
  type ConnectResult,
  type Mapping,
} from "@/components/admin/import-shared"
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

type SignIn = Schemas["JellyfinSignInResponse"]
type PreviewBody = Omit<Schemas["JellyfinPreviewRequest"], "users">

/** The last server signed in to or connected to, so importing again starts there (per device). */
const URL_KEY = "stroopwafelcast.import.jellyfinUrl"

function storedUrl() {
  try {
    return localStorage.getItem(URL_KEY) ?? ""
  } catch {
    return ""
  }
}

function rememberUrl(url: string) {
  try {
    localStorage.setItem(URL_KEY, url.trim())
  } catch {
    // Private mode: typed again next time.
  }
}

const signInQuery = (session: string) =>
  $api.queryOptions("get", "/api/import/jellyfin/signin/{session}", {
    params: { path: { session } },
  })

/**
 * Jellyfin or Emby in Administration → Import: sign in with an account there (an administrator imports everyone, anyone
 * else only themselves). The password goes to the server once and isn't kept; the token it gives stays on our server
 * (this page only holds the sign-in's session) and is signed out after the import. Advanced: an API key instead.
 */
export function JellyfinFlow({
  session,
  onSession,
  onPreviewed,
}: {
  session: string | null
  onSession: (session: string | null) => void
  /** With the sign-in the preview used (null: an API key). */
  onPreviewed: (session: string | null) => void
}) {
  const queryClient = useQueryClient()
  // Shared by the sign-in and the API key forms, so switching keeps the address.
  const [url, setUrl] = useState(storedUrl)
  const [usingKey, setUsingKey] = useState(false)

  const status = $api.useQuery(
    "get",
    "/api/import/jellyfin/signin/{session}",
    { params: { path: { session: session ?? "" } } },
    { enabled: !!session, retry: false, staleTime: 60_000 }
  )

  // The sign-in ended on the server (the import was done, half an hour unused, a restart): sign in again.
  useEffect(() => {
    if (session && status.isError) onSession(null)
  }, [session, status.isError, onSession])

  const signOut = useMutation({
    mutationFn: (id: string) =>
      fetchClient.DELETE("/api/import/jellyfin/signin/{session}", {
        params: { path: { session: id } },
      }),
    onSettled: () => onSession(null),
  })

  const preview = (body: PreviewBody) => async (users: Mapping[]) => {
    const result = await unwrap(
      fetchClient.POST("/api/import/jellyfin/preview", {
        body: { ...body, users },
      })
    )
    queryClient.setQueryData(importStatusQuery().queryKey, result)
    onPreviewed(body.session ?? null)
  }

  if (usingKey)
    return (
      <KeyFlow
        url={url}
        onUrl={setUrl}
        onBack={() => setUsingKey(false)}
        preview={(apiKey) => preview({ session: null, url, apiKey })}
      />
    )

  if (!session)
    return (
      <SignInForm
        url={url}
        onUrl={setUrl}
        onSignedIn={(signIn) => {
          queryClient.setQueryData(
            signInQuery(signIn.session!).queryKey,
            signIn
          )
          onSession(signIn.session)
        }}
        onUseKey={() => setUsingKey(true)}
      />
    )

  if (!status.data) return <Spinner />

  return (
    <SignedIn
      signIn={status.data}
      onSignOut={() => signOut.mutate(session)}
      preview={preview({ session, url: null, apiKey: null })}
    />
  )
}

function SignInForm({
  url,
  onUrl,
  onSignedIn,
  onUseKey,
}: {
  url: string
  onUrl: (url: string) => void
  onSignedIn: (signIn: SignIn) => void
  onUseKey: () => void
}) {
  const id = useId()
  const [username, setUsername] = useState("")
  const [password, setPassword] = useState("")
  const signIn = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/import/jellyfin/signin", {
          body: { url, username, password },
        })
      ),
    onSuccess: (result) => {
      if (!result.ok || !result.session) return
      rememberUrl(url)
      onSignedIn(result)
    },
  })
  const failed = signIn.data && !signIn.data.ok ? signIn.data.error : null

  return (
    <form
      className="max-w-xl"
      onSubmit={(e) => {
        e.preventDefault()
        signIn.mutate()
      }}
    >
      <FieldGroup className="gap-3">
        <ServerField id={`${id}-url`} url={url} onUrl={onUrl} />
        <div className="grid gap-3 sm:grid-cols-[1fr_1fr_auto] sm:items-end">
          <Field>
            <FieldLabel htmlFor={`${id}-username`}>Username</FieldLabel>
            <Input
              id={`${id}-username`}
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              autoComplete="off"
              autoCapitalize="none"
              autoCorrect="off"
              spellCheck={false}
              required
            />
          </Field>
          <Field>
            <FieldLabel htmlFor={`${id}-password`}>Password</FieldLabel>
            <Input
              id={`${id}-password`}
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              autoComplete="off"
            />
          </Field>
          <Button type="submit" variant="outline" disabled={signIn.isPending}>
            {signIn.isPending && <Spinner data-icon="inline-start" />}
            Sign in
          </Button>
        </div>
        <Button
          type="button"
          size="xs"
          variant="link"
          className="h-auto self-start p-0"
          onClick={onUseKey}
        >
          Use an API key instead
        </Button>
        {failed && (
          <FieldError data-testid="import-connect">{failed}</FieldError>
        )}
        {signIn.isError && (
          <FieldError>Couldn&apos;t ask the server here to sign in.</FieldError>
        )}
      </FieldGroup>
    </form>
  )
}

function SignedIn({
  signIn,
  onSignOut,
  preview,
}: {
  signIn: SignIn
  onSignOut: () => void
  preview: (users: Mapping[]) => Promise<void>
}) {
  const run = useMutation({ mutationFn: preview })
  const product = signIn.server?.product ?? "the server"
  return (
    <div className="flex flex-col gap-4">
      <div className="flex max-w-xl flex-col gap-1">
        <p className="text-xs" data-testid="jellyfin-account">
          Signed in to {product} as{" "}
          <span className="font-medium">{signIn.account}</span>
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
        {!signIn.ok && (
          <FieldError data-testid="import-connect">{signIn.error}</FieldError>
        )}
      </div>
      {signIn.server?.ok && (
        <PeopleStep
          server={signIn.server}
          onPreview={(users) => run.mutate(users)}
          pending={run.isPending}
          error={run.error}
        />
      )}
    </div>
  )
}

function KeyFlow({
  url,
  onUrl,
  onBack,
  preview,
}: {
  url: string
  onUrl: (url: string) => void
  onBack: () => void
  preview: (apiKey: string) => (users: Mapping[]) => Promise<void>
}) {
  const id = useId()
  const [apiKey, setApiKey] = useState("")
  const [server, setServer] = useState<ConnectResult | null>(null)

  const connect = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.POST("/api/import/jellyfin/connect", {
          body: { url, apiKey },
        })
      ),
    onSuccess: (result) => {
      if (result.ok) rememberUrl(url)
      setServer(result)
    },
  })
  const run = useMutation({
    mutationFn: (users: Mapping[]) => preview(apiKey)(users),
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
            <ServerField
              id={`${id}-url`}
              url={url}
              onUrl={(value) => {
                onUrl(value)
                setServer(null)
              }}
            />
            <Field>
              <FieldLabel htmlFor={`${id}-key`}>API key</FieldLabel>
              <Input
                id={`${id}-key`}
                type="password"
                value={apiKey}
                onChange={(e) => {
                  setApiKey(e.target.value)
                  setServer(null)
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
            Jellyfin: Dashboard → API Keys. Emby: Settings → API Keys. The key
            is used for this import only and isn&apos;t kept.{" "}
            <Button
              type="button"
              size="xs"
              variant="link"
              className="h-auto p-0"
              onClick={onBack}
            >
              Sign in instead
            </Button>
          </FieldDescription>
          {server && !server.ok && (
            <FieldError data-testid="import-connect">{server.error}</FieldError>
          )}
          {connect.isError && (
            <FieldError>
              Couldn&apos;t ask the server here to connect.
            </FieldError>
          )}
        </FieldGroup>
      </form>

      {server?.ok && (
        <PeopleStep
          server={server}
          onPreview={(users) => run.mutate(users)}
          pending={run.isPending}
          error={run.error}
        />
      )}
    </div>
  )
}

function ServerField({
  id,
  url,
  onUrl,
}: {
  id: string
  url: string
  onUrl: (url: string) => void
}) {
  return (
    <Field>
      <FieldLabel htmlFor={id}>Server</FieldLabel>
      <Input
        id={id}
        value={url}
        onChange={(e) => onUrl(e.target.value)}
        placeholder="http://your-server:8096"
        className="font-mono text-xs"
        spellCheck={false}
        required
      />
    </Field>
  )
}
