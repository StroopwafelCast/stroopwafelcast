import { useId, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { createFileRoute, redirect, useNavigate } from "@tanstack/react-router"
import { $api, ApiError, fetchClient, unwrap, type Me } from "@/api/client"
import { meQuery, setSession, setupStatusQuery } from "@/api/session"
import {
  OpenInApp,
  SignInCodeView,
  useSignInCode,
} from "@/components/auth/code-sign-in"
import { AuthLayout } from "@/components/layout/auth-layout"
import { Button } from "@/components/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"
import { PRODUCT_NAME, useBranding } from "@/lib/branding"
import { Checkbox } from "@/components/ui/checkbox"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { toast } from "sonner"
import { signInProblem } from "@/lib/sign-in-provider"
import { codeOfRedirect } from "@/lib/sign-in-code"
import { cleanCode, needsCode } from "@/lib/two-factor"
import { changeServer, inXboxApp, useTv } from "@/lib/tv/tv-mode"
import { useTvAutoFocus } from "@/lib/tv/use-tv-autofocus"

export const Route = createFileRoute("/login")({
  validateSearch: (
    search: Record<string, unknown>
  ): { redirect?: string; provider?: string } => ({
    // What went wrong at the sign-in provider (lib/sign-in-provider.ts).
    provider: typeof search.provider === "string" ? search.provider : undefined,
    redirect:
      typeof search.redirect === "string" && search.redirect.startsWith("/")
        ? search.redirect
        : undefined,
  }),
  beforeLoad: async ({ context }) => {
    const status = await context.queryClient.ensureQueryData(setupStatusQuery)
    if (!status.isSetupComplete) throw redirect({ to: "/setup" })
    const me = await context.queryClient.ensureQueryData(meQuery)
    if (me) throw redirect({ to: "/" })
  },
  component: LoginPage,
})

function LoginPage() {
  const branding = useBranding()
  const { redirect: redirectTo, provider: providerResult } = Route.useSearch()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const tv = useTv()
  // Codes are for home unless Administration → Users → Security allows them from anywhere (docs/sign-in-security.md).
  const status = useQuery(setupStatusQuery).data
  const codes = status?.codeSignIn ?? false
  // Not on a TV: a provider's page has no controller support, and a code does the same there.
  const provider = tv ? null : (status?.provider ?? null)
  // A phone that scanned a TV's QR, signed out here: the app can approve the code instead.
  const appCode = codeOfRedirect(redirectTo)
  // The TV layout starts on a code (typing a password with a controller is the worst part); elsewhere it's a button.
  // Once asked for, the code keeps waiting while the password form shows, so going back finds it as it was.
  const [view, setView] = useState<"code" | "password">(
    tv && codes ? "code" : "password"
  )
  const [wantsCode, setWantsCode] = useState(tv && codes)
  const [username, setUsername] = useState("")
  const [password, setPassword] = useState("")
  const [rememberMe, setRememberMe] = useState(true)
  // Refused at the provider as not linked: signing in with a password links that account, unless they cancel.
  const notLinked = providerResult === "not-linked"
  const pendingLink = useQuery(
    $api.queryOptions("get", "/api/auth/provider/pending", undefined, {
      enabled: notLinked,
      staleTime: 0,
    })
  )
  const linkName = (notLinked && pendingLink.data?.name) || null
  const [ownError, setError] = useState<string | null>(null)
  const error =
    ownError ??
    (linkName || pendingLink.isLoading
      ? null
      : signInProblem(providerResult, status?.provider ?? "the provider"))
  const [pending, setPending] = useState(false)
  // The password was right, and the account has two-factor authentication: its code comes next.
  const [codeStep, setCodeStep] = useState(false)

  // `href`, not `to`: the page asked for may carry a query (`/link?code=…` from a phone's QR scan).
  const signedIn = async (me: Me) => {
    setSession(queryClient, me)
    await navigate({ href: redirectTo ?? "/" })
  }
  const code = useSignInCode(
    wantsCode,
    view === "code",
    (me) => void signedIn(me)
  )

  const signIn = async (twoFactorCode?: string) => {
    setPending(true)
    setError(null)
    try {
      const me = await unwrap(
        fetchClient.POST("/api/auth/login", {
          body: {
            username,
            password,
            rememberMe,
            code: twoFactorCode,
            linkProvider: !!linkName,
          },
        })
      )
      if (linkName) toast.success(`${linkName} linked`)
      await signedIn(me)
    } catch (err) {
      setPending(false)
      if (needsCode(err) && !twoFactorCode) {
        setCodeStep(true)
        // Asking for the code is no error; paused codes are.
        if ((err as ApiError).status === 401) return
      }
      setError(
        // The per-address limit says nothing; a paused account says so itself.
        err instanceof ApiError && err.status === 429 && !err.problem?.title
          ? "Too many attempts. Wait a minute and try again."
          : err instanceof Error
            ? err.message
            : "Sign-in failed."
      )
    }
  }

  const cancelLink = async () => {
    await fetchClient.DELETE("/api/auth/provider/pending").catch(() => {})
    setError(null)
    await navigate({
      to: "/login",
      search: { redirect: redirectTo },
      replace: true,
    })
  }

  const signInWithProvider = async () => {
    setPending(true)
    setError(null)
    try {
      const { url } = await unwrap(
        fetchClient.POST("/api/auth/provider", {
          body: { redirect: redirectTo, rememberMe },
        })
      )
      window.location.assign(url)
    } catch (err) {
      setPending(false)
      setError(err instanceof Error ? err.message : "Sign-in failed.")
    }
  }

  const changeServerButton = inXboxApp() && (
    <Button
      type="button"
      variant="ghost"
      onClick={changeServer}
      className="w-full"
    >
      Change server
    </Button>
  )

  if (view === "code")
    return (
      <AuthLayout>
        <Card>
          <CardHeader>
            <CardTitle>Sign in with a code</CardTitle>
          </CardHeader>
          <CardContent className="flex flex-col gap-3">
            <SignInCodeView code={code.code} onAgain={code.again} />
            <PasswordButton onClick={() => setView("password")} />
            {changeServerButton}
          </CardContent>
        </Card>
      </AuthLayout>
    )

  if (codeStep)
    return (
      <AuthLayout>
        <Card>
          <CardHeader>
            <CardTitle>Two-factor authentication</CardTitle>
          </CardHeader>
          <CardContent>
            <TwoFactorCode
              pending={pending}
              error={error}
              onSubmit={(typed) => void signIn(typed)}
              onBack={() => {
                setCodeStep(false)
                setError(null)
              }}
            />
          </CardContent>
        </Card>
      </AuthLayout>
    )

  return (
    <AuthLayout>
      <Card>
        <CardHeader>
          <CardTitle className="break-words">
            {linkName ? `Link ${linkName} to your account` : "Sign in"}
          </CardTitle>
          <CardDescription>
            {linkName
              ? "Sign in with your password once."
              : `Welcome back to ${branding.name ?? PRODUCT_NAME}.`}
          </CardDescription>
        </CardHeader>
        <CardContent>
          <form
            onSubmit={(e) => {
              e.preventDefault()
              void signIn()
            }}
            onKeyDown={(e) => {
              // B on a controller (Escape): back to the code, not to the page before.
              if (e.key === "Escape" && wantsCode) {
                e.preventDefault()
                setView("code")
              }
            }}
          >
            <FieldGroup className="gap-3">
              {appCode && <OpenInApp code={appCode} />}
              <Field>
                <FieldLabel htmlFor="username">Username</FieldLabel>
                <Input
                  id="username"
                  autoComplete="username"
                  autoCapitalize="none"
                  autoCorrect="off"
                  spellCheck={false}
                  enterKeyHint="next"
                  autoFocus
                  value={username}
                  onChange={(e) => setUsername(e.target.value)}
                  required
                />
              </Field>
              <Field>
                <FieldLabel htmlFor="password">Password</FieldLabel>
                <Input
                  id="password"
                  type="password"
                  autoComplete="current-password"
                  enterKeyHint="go"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  required
                />
              </Field>
              <Field orientation="horizontal">
                <Checkbox
                  id="remember"
                  checked={rememberMe}
                  onCheckedChange={(v) => setRememberMe(v === true)}
                />
                <FieldLabel htmlFor="remember" className="font-normal">
                  Keep me signed in
                </FieldLabel>
              </Field>
              {error && <FieldError>{error}</FieldError>}
              <Button
                type="submit"
                size="lg"
                disabled={pending}
                className="w-full"
              >
                {pending && <Spinner data-icon="inline-start" />}
                {linkName ? "Link and sign in" : "Sign in"}
              </Button>
              {linkName && (
                <Button
                  type="button"
                  variant="ghost"
                  disabled={pending}
                  onClick={() => void cancelLink()}
                  className="w-full"
                >
                  Cancel
                </Button>
              )}
              {provider && !linkName && (
                <Button
                  type="button"
                  size="lg"
                  variant="outline"
                  disabled={pending}
                  onClick={() => void signInWithProvider()}
                  className="w-full"
                >
                  Sign in with {provider}
                </Button>
              )}
              {codes && !linkName && (
                <Button
                  type="button"
                  variant="ghost"
                  onClick={() => {
                    setWantsCode(true)
                    setView("code")
                  }}
                  className="w-full"
                >
                  Sign in with a code
                </Button>
              )}
              {changeServerButton}
            </FieldGroup>
          </form>
        </CardContent>
      </Card>
    </AuthLayout>
  )
}

/** The second step: the authenticator app's six digits (sent as the last one is typed), or a recovery code. */
function TwoFactorCode({
  pending,
  error,
  onSubmit,
  onBack,
}: {
  pending: boolean
  error: string | null
  onSubmit: (code: string) => void
  onBack: () => void
}) {
  const id = useId()
  const [recovery, setRecovery] = useState(false)
  const [code, setCode] = useState("")
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        if (!pending) onSubmit(code)
      }}
      onKeyDown={(e) => {
        // B on a controller (Escape): back to the password.
        if (e.key === "Escape") {
          e.preventDefault()
          onBack()
        }
      }}
    >
      <FieldGroup className="gap-3">
        <Field data-invalid={!!error || undefined}>
          <FieldLabel htmlFor={id}>
            {recovery ? "Recovery code" : "Code from your authenticator app"}
          </FieldLabel>
          <Input
            key={recovery ? "recovery" : "app"}
            id={id}
            inputMode={recovery ? "text" : "numeric"}
            autoComplete={recovery ? "off" : "one-time-code"}
            autoCapitalize="characters"
            autoCorrect="off"
            spellCheck={false}
            enterKeyHint="go"
            autoFocus
            className="font-mono"
            value={code}
            onChange={(e) => {
              const next = cleanCode(e.target.value, recovery)
              setCode(next)
              if (!recovery && next.length === 6 && next !== code && !pending)
                onSubmit(next)
            }}
            required
          />
          {error && <FieldError>{error}</FieldError>}
        </Field>
        <Button type="submit" size="lg" disabled={pending} className="w-full">
          {pending && <Spinner data-icon="inline-start" />}
          Sign in
        </Button>
        <Button
          type="button"
          variant="ghost"
          className="w-full"
          onClick={() => {
            setRecovery((r) => !r)
            setCode("")
          }}
        >
          {recovery ? "Use the authenticator app" : "Use a recovery code"}
        </Button>
        <Button
          type="button"
          variant="ghost"
          className="w-full"
          onClick={onBack}
        >
          Back
        </Button>
      </FieldGroup>
    </form>
  )
}

/** "Use a password": where a controller starts on the code view (one press of A). */
function PasswordButton({ onClick }: { onClick: () => void }) {
  const ref = useTvAutoFocus<HTMLButtonElement>()
  return (
    <Button
      ref={ref}
      type="button"
      variant="outline"
      data-tv-autofocus
      onClick={onClick}
      className="w-full"
    >
      Use a password
    </Button>
  )
}
