import { useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { createFileRoute, redirect, useNavigate } from "@tanstack/react-router"
import { ApiError, fetchClient, unwrap, type Me } from "@/api/client"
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
import { Checkbox } from "@/components/ui/checkbox"
import {
  Field,
  FieldError,
  FieldGroup,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import { codeOfRedirect } from "@/lib/sign-in-code"
import { changeServer, inXboxApp, useTv } from "@/lib/tv/tv-mode"
import { useTvAutoFocus } from "@/lib/tv/use-tv-autofocus"

export const Route = createFileRoute("/login")({
  validateSearch: (search: Record<string, unknown>): { redirect?: string } => ({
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
  const { redirect: redirectTo } = Route.useSearch()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const tv = useTv()
  // Codes are for home unless Administration → Sign-in allows them from anywhere (docs/sign-in-security.md).
  const codes = useQuery(setupStatusQuery).data?.codeSignIn ?? false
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
  const [error, setError] = useState<string | null>(null)
  const [pending, setPending] = useState(false)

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

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setPending(true)
    setError(null)
    try {
      const me = await unwrap(
        fetchClient.POST("/api/auth/login", {
          body: { username, password, rememberMe },
        })
      )
      await signedIn(me)
    } catch (err) {
      setError(
        // The per-address limit says nothing; a paused account says so itself.
        err instanceof ApiError && err.status === 429 && !err.problem?.title
          ? "Too many attempts. Wait a minute and try again."
          : err instanceof Error
            ? err.message
            : "Sign-in failed."
      )
      setPending(false)
    }
  }

  const changeServerButton = inXboxApp() && (
    <Button
      type="button"
      variant="ghost"
      onClick={changeServer}
      className="w-full"
    >
      Change server…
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

  return (
    <AuthLayout>
      <Card>
        <CardHeader>
          <CardTitle>Sign in</CardTitle>
          <CardDescription>Welcome back to StroopwafelCast.</CardDescription>
        </CardHeader>
        <CardContent>
          <form
            onSubmit={submit}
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
                Sign in
              </Button>
              {codes && (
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
