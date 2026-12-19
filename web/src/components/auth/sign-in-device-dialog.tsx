import { useEffect, useLayoutEffect, useRef, useState } from "react"
import { useMutation, useQuery } from "@tanstack/react-query"
import { ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { OpenInApp } from "@/components/auth/code-sign-in"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Spinner } from "@/components/ui/spinner"
import {
  CheckCircleIcon,
  CloseIcon,
  DeviceBrowserIcon,
  DevicePhoneIcon,
  DeviceTabletIcon,
  DeviceTvIcon,
  DeviceXboxIcon,
} from "@/lib/icons"
import {
  CODE_LENGTH,
  formatCode,
  normalizeCode,
  typeCode,
} from "@/lib/sign-in-code"
import { useTv } from "@/lib/tv/tv-mode"
import { useMe } from "@/lib/use-me"

const message = (err: unknown) =>
  err instanceof ApiError && err.status === 429
    ? "Too many wrong codes. Wait a few minutes and try again."
    : err instanceof Error
      ? err.message
      : "That didn't work."

/**
 * Signing another device in (a TV, a computer) with its code (docs/sign-in-with-a-code.md): typed here, or from its QR
 * or its notice (`initialCode`); then the device that asked and its network, and Sign in as … or Deny. A device on
 * another network is marked, since someone else may be showing you their code. One size for every step, so nothing
 * moves.
 */
export function SignInDeviceDialog({
  open,
  onOpenChange,
  initialCode = null,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  initialCode?: string | null
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="h-56 grid-rows-[auto_minmax(0,1fr)] sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Sign in another device</DialogTitle>
        </DialogHeader>
        {open && (
          <Steps initialCode={initialCode} onDone={() => onOpenChange(false)} />
        )}
      </DialogContent>
    </Dialog>
  )
}

function Steps({
  initialCode,
  onDone,
}: {
  initialCode: string | null
  onDone: () => void
}) {
  // The code being looked up: a whole one, until the field changes again.
  const [code, setCode] = useState(initialCode)
  const [typed, setTyped] = useState(formatCode(initialCode ?? ""))
  // A QR's code shows its field only when it turns out wrong; from then on the field stays.
  const [showField, setShowField] = useState(!initialCode)
  const info = useQuery({
    queryKey: ["sign-in-code", code],
    queryFn: () =>
      unwrap(
        fetchClient.GET("/api/auth/codes/{code}", {
          params: { path: { code: code! } },
        })
      ),
    enabled: !!code,
    retry: false,
    staleTime: Infinity,
    gcTime: 0,
  })

  if (code && info.data)
    return <CodeStep code={code} device={info.data} onDone={onDone} />
  if (!showField && info.isPending)
    return (
      <Step>
        <div className="flex flex-1 items-center justify-center">
          <Spinner />
        </div>
      </Step>
    )
  return (
    <TypeStep
      typed={typed}
      onType={(text) => {
        setShowField(true)
        setTyped(text)
        setCode(normalizeCode(text))
      }}
      onRetry={() => {
        setShowField(true)
        void info.refetch()
      }}
      checking={!!code && info.isFetching}
      failure={code && info.isError ? message(info.error) : undefined}
    />
  )
}

/**
 * Focuses a step's button once the dialog has settled: the dialog takes the focus itself when what had it goes, and a
 * controller can't leave from there.
 */
function useFocusLater(on: boolean) {
  const ref = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    if (!on) return
    const timer = setTimeout(() => ref.current?.focus(), 50)
    return () => clearTimeout(timer)
  }, [on])
  return ref
}

/** A step: its content, and its buttons at the bottom right. */
function Step({
  footer,
  children,
}: {
  footer?: React.ReactNode
  children: React.ReactNode
}) {
  return (
    <div className="flex min-h-0 flex-col gap-4">
      <div className="-m-1 flex min-h-0 flex-1 flex-col gap-3 overflow-y-auto p-1">
        {children}
      </div>
      <div className="flex min-h-7 justify-end gap-2">{footer}</div>
    </div>
  )
}

/** The code's field: its last character looks the code up by itself, and a wrong one stays there to correct. */
function TypeStep({
  typed,
  onType,
  onRetry,
  checking,
  failure,
}: {
  typed: string
  onType: (text: string) => void
  onRetry: () => void
  checking: boolean
  failure?: string
}) {
  // Next was pressed before the code was whole.
  const [tooShort, setTooShort] = useState(false)
  const whole = typed.replace("-", "").length === CODE_LENGTH
  const error =
    failure ??
    (whole && !normalizeCode(typed)
      ? "That code isn't valid or has expired."
      : tooShort
        ? "A code has 6 letters and digits."
        : undefined)
  const input = useRef<HTMLInputElement>(null)
  // Where the cursor goes after a change inside the code: the dash moves the text, and React then puts it at the end.
  const cursor = useRef<number>(null)
  useLayoutEffect(() => {
    if (cursor.current === null) return
    input.current?.setSelectionRange(cursor.current, cursor.current)
    cursor.current = null
  }, [typed])

  const change = (e: React.ChangeEvent<HTMLInputElement>) => {
    const { value, selectionStart: at } = e.target
    const text = typeCode(value, typed)
    if (text === typed) {
      // The code was whole already: nothing changes, and the cursor stays.
      if (at !== null && at < value.length)
        requestAnimationFrame(() =>
          input.current?.setSelectionRange(at - 1, at - 1)
        )
      return
    }
    cursor.current =
      at !== null && at < value.length
        ? typeCode(value.slice(0, at), value).length
        : null
    setTooShort(false)
    onType(text)
  }

  return (
    <form
      className="contents"
      onSubmit={(e) => {
        e.preventDefault()
        if (checking) return
        if (normalizeCode(typed)) onRetry()
        else setTooShort(true)
      }}
    >
      <Step
        footer={
          <Button type="submit">
            {checking && <Spinner data-icon="inline-start" />}
            Next
          </Button>
        }
      >
        <Field data-invalid={!!error || undefined}>
          <FieldLabel htmlFor="code">Code</FieldLabel>
          <Input
            ref={input}
            id="code"
            autoComplete="off"
            autoCapitalize="characters"
            autoCorrect="off"
            spellCheck={false}
            autoFocus
            value={typed}
            onChange={change}
            aria-invalid={!!error || undefined}
            className="h-12 text-center font-mono text-xl tracking-widest uppercase md:text-xl"
          />
          {error ? (
            <FieldError>{error}</FieldError>
          ) : (
            <FieldDescription>
              It&apos;s on the other device&apos;s sign-in page.
            </FieldDescription>
          )}
        </Field>
      </Step>
    </form>
  )
}

const DEVICE_ICONS: Record<Schemas["DeviceKind"], typeof CloseIcon> = {
  Browser: DeviceBrowserIcon,
  Phone: DevicePhoneIcon,
  Tablet: DeviceTabletIcon,
  Tv: DeviceTvIcon,
  Xbox: DeviceXboxIcon,
}

/** How long Sign in as … waits, so a click meant for what was there before can't approve a device. */
const APPROVE_AFTER_MS = 1000

/** The device that asked, to approve or deny. */
function CodeStep({
  code,
  device,
  onDone,
}: {
  code: string
  device: Schemas["SignInCodeInfo"]
  onDone: () => void
}) {
  const me = useMe()
  // Not onto Sign in as …: the press that typed the last character must not approve when it comes twice.
  const deny = useFocusLater(useTv())
  const answer = useMutation({
    mutationFn: (verb: "approve" | "deny") =>
      unwrap(
        verb === "approve"
          ? fetchClient.POST("/api/auth/codes/{code}/approve", {
              params: { path: { code } },
            })
          : fetchClient.POST("/api/auth/codes/{code}/deny", {
              params: { path: { code } },
            })
      ),
  })

  const done = useFocusLater(answer.isSuccess)
  const [ready, setReady] = useState(false)
  useEffect(() => {
    const timer = setTimeout(() => setReady(true), APPROVE_AFTER_MS)
    return () => clearTimeout(timer)
  }, [])

  if (answer.isSuccess) {
    const approved = answer.variables === "approve"
    return (
      <Step
        footer={
          <Button ref={done} onClick={onDone}>
            Done
          </Button>
        }
      >
        <div className="flex flex-1 flex-col items-center justify-center gap-2 text-sm">
          <Icon
            icon={approved ? CheckCircleIcon : CloseIcon}
            className={`size-10 ${approved ? "text-emerald-500" : "text-muted-foreground"}`}
          />
          <p role="status" data-testid="link-done">
            {approved ? "Signed in." : "Denied."}
          </p>
        </div>
      </Step>
    )
  }

  return (
    <Step
      footer={
        <>
          <Button
            ref={deny}
            variant="outline"
            onClick={() => answer.mutate("deny")}
            disabled={answer.isPending}
          >
            Deny
          </Button>
          <Button
            onClick={() => answer.mutate("approve")}
            disabled={!ready || answer.isPending}
            className="min-w-0 shrink"
          >
            {answer.isPending && answer.variables === "approve" && (
              <Spinner data-icon="inline-start" />
            )}
            <span className="truncate">Sign in as {me.displayName}</span>
          </Button>
        </>
      }
    >
      <div className="flex flex-1 items-center gap-4 px-2">
        <div className="flex size-20 shrink-0 items-center justify-center rounded-xl bg-muted">
          <Icon icon={DEVICE_ICONS[device.kind]} className="size-10" />
        </div>
        <div className="min-w-0 text-sm text-muted-foreground">
          <div
            data-testid="link-device"
            className="text-base font-medium break-words text-foreground"
          >
            {device.device ?? "Unknown device"}
          </div>
          <div data-testid="link-address" className="break-all">
            {device.address}
          </div>
          <div
            data-testid="link-network"
            className={device.sameNetwork ? undefined : "text-destructive"}
          >
            {device.sameNetwork ? "This network" : "Another network"}
          </div>
        </div>
      </div>
      <OpenInApp code={code} />
      {answer.isError && <FieldError>{message(answer.error)}</FieldError>}
    </Step>
  )
}
