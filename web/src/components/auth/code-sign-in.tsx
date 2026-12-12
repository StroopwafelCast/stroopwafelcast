import { useEffect, useEffectEvent, useMemo, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { ApiError, fetchClient, unwrap, type Me } from "@/api/client"
import { setupStatusQuery } from "@/api/session"
import { Button, buttonVariants } from "@/components/ui/button"
import { Spinner } from "@/components/ui/spinner"
import { appLink, formatCode, linkUrl, qrPath } from "@/lib/sign-in-code"

/** Where this device's sign-in code is (docs/sign-in-with-a-code.md). */
export type SignInCode =
  | { kind: "loading" }
  | { kind: "waiting"; code: string }
  | { kind: "denied" }
  | { kind: "stopped" }
  | { kind: "error"; message: string }

const POLL_MS = 2000
/** New codes in a row as each one expires (an hour of a TV left on the sign-in page), then a button asks again. */
const MAX_CODES = 6

const sleep = (ms: number) => new Promise((done) => setTimeout(done, ms))

/**
 * Signing this device in with a code, once `active`: asks the server for one and polls with its secret (every 2 s,
 * not while the page is hidden), with a new code when one expires; `onSignedIn` gets the person once someone signed
 * in elsewhere approved it. In development StrictMode starts it twice; the first code just expires.
 */
export function useSignInCode(active: boolean, onSignedIn: (me: Me) => void) {
  const [code, setCode] = useState<SignInCode>({ kind: "loading" })
  const [round, setRound] = useState(0)
  const signedIn = useEffectEvent(onSignedIn)

  useEffect(() => {
    if (!active) return
    let stopped = false
    const run = async () => {
      for (let i = 0; i < MAX_CODES; i++) {
        let started
        try {
          started = await unwrap(fetchClient.POST("/api/auth/codes"))
        } catch (err) {
          if (!stopped)
            setCode({
              kind: "error",
              message:
                err instanceof ApiError && err.status === 429
                  ? "Too many codes. Wait a minute and try again."
                  : err instanceof Error
                    ? err.message
                    : "No code could be made.",
            })
          return
        }
        if (stopped) return
        setCode({ kind: "waiting", code: started.code })
        for (;;) {
          await sleep(POLL_MS)
          if (stopped) return
          if (document.hidden) continue
          let status
          try {
            status = await unwrap(
              fetchClient.POST("/api/auth/codes/poll", {
                body: { secret: started.secret },
              })
            )
          } catch {
            continue // the server away for a moment: ask again
          }
          if (stopped) return
          if (status.state === "Approved" && status.me) {
            signedIn(status.me)
            return
          }
          if (status.state === "Denied") {
            setCode({ kind: "denied" })
            return
          }
          if (status.state === "Expired") break
        }
      }
      if (!stopped) setCode({ kind: "stopped" })
    }
    void run()
    return () => {
      stopped = true
    }
  }, [active, round])

  const again = () => {
    setCode({ kind: "loading" })
    setRound((r) => r + 1)
  }
  return { code, again }
}

/** The code, large, and a QR of where a phone approves it; or why there's none, with a button for a new one. */
export function SignInCodeView({
  code,
  onAgain,
}: {
  code: SignInCode
  onAgain: () => void
}) {
  const qr = useMemo(
    () =>
      code.kind === "waiting"
        ? qrPath(linkUrl(window.location.origin, code.code))
        : null,
    [code]
  )
  if (code.kind === "loading")
    return (
      <div className="flex h-56 items-center justify-center">
        <Spinner />
      </div>
    )
  if (code.kind !== "waiting")
    return (
      <div className="flex flex-col items-center gap-3 py-6 text-center">
        <p className="text-muted-foreground" role="status">
          {code.kind === "denied"
            ? "The code was denied."
            : code.kind === "error"
              ? code.message
              : "The code expired."}
        </p>
        <Button variant="outline" onClick={onAgain}>
          New code
        </Button>
      </div>
    )
  return (
    <div className="flex flex-col items-center gap-3">
      <div
        data-testid="sign-in-code"
        className="font-mono text-4xl font-semibold tracking-[0.15em] tabular-nums"
      >
        {formatCode(code.code)}
      </div>
      {qr && (
        <svg
          data-testid="sign-in-qr"
          role="img"
          aria-label={`QR code for ${window.location.host}/link`}
          viewBox={`0 0 ${qr.size} ${qr.size}`}
          shapeRendering="crispEdges"
          className="size-40 rounded-md bg-white text-black"
        >
          <path d={qr.path} fill="currentColor" />
        </svg>
      )}
      <p className="text-muted-foreground">{window.location.host}/link</p>
    </div>
  )
}

/**
 * "Open in the app" for a TV's code (docs/phone-app.md): on Android, when someone uses the phone app with this server.
 * The app opens on the code when it's installed; otherwise the browser stays here.
 */
export function OpenInApp({ code }: { code: string }) {
  const phoneApp = useQuery(setupStatusQuery).data?.phoneApp ?? false
  if (!phoneApp || !/Android/i.test(navigator.userAgent)) return null
  return (
    <a
      href={appLink(code, window.location.href)}
      data-testid="open-in-app"
      className={buttonVariants({ variant: "outline", className: "w-full" })}
    >
      Open in the app
    </a>
  )
}
