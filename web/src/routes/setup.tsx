import { useEffect, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { createFileRoute, redirect, useNavigate } from "@tanstack/react-router"
import { ApiError, fetchClient, unwrap } from "@/api/client"
import { meQuery, setSession, setupStatusQuery } from "@/api/session"
import { Icon } from "@/components/icon"
import { SetupWindow } from "@/components/layout/setup-window"
import {
  PathInput,
  useFolderExample,
  useUsualFolder,
} from "@/components/library/library-form"
import {
  LibraryAdvancedOptions,
  LibraryMetadataOptions,
} from "@/components/library/library-options"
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
import { Spinner } from "@/components/ui/spinner"
import {
  AddIcon,
  AppStoreIcon,
  CheckIcon,
  ChevronRightIcon,
  CloseIcon,
  MoviesIcon,
  MusicIcon,
  PlayStoreIcon,
  ShowsIcon,
  TvLayoutIcon,
} from "@/lib/icons"
import {
  DEFAULT_LIBRARY_OPTIONS,
  type LibraryOptions,
} from "@/lib/library-options"
import {
  clearSetupProgress,
  firstScans,
  isSettingUp,
  loadSetupProgress,
  saveSetupProgress,
  type SetupKind,
  type SetupProgress,
  type SetupStep,
} from "@/lib/setup-progress"

export const Route = createFileRoute("/setup")({
  beforeLoad: async ({ context }) => {
    // Always ask the server: another browser may have finished setup.
    const status = await context.queryClient.fetchQuery({
      ...setupStatusQuery,
      staleTime: 0,
    })
    if (status.isSetupComplete) {
      // The account is there, but whoever made it is still in the wizard.
      const me = await context.queryClient.ensureQueryData(meQuery)
      if (!me || !isSettingUp(me.id)) throw redirect({ to: "/" })
    } else if (loadSetupProgress()?.userId) {
      // From before the server was emptied.
      clearSetupProgress()
    }
  },
  component: SetupPage,
})

const KINDS = [
  {
    type: "Movies",
    label: "Movies",
    icon: MoviesIcon,
    title: "Your movies",
    question: "Which folder are your movies in?",
  },
  {
    type: "Shows",
    label: "TV shows",
    icon: ShowsIcon,
    title: "Your TV shows",
    question: "Which folder are your TV shows in?",
  },
  {
    type: "Music",
    label: "Music",
    icon: MusicIcon,
    title: "Your music",
    question: "Which folder is your music in?",
  },
] as const

type Kind = (typeof KINDS)[number]
/** A kind without folders is untouched: its page then offers its usual folder, when that's there. */
type Folders = SetupProgress["folders"]

/** The wizard: a welcome, the account, what there is, a page for each kind's folders, and a summary that saves them. */
function SetupPage() {
  const queryClient = useQueryClient()
  const [saved] = useState(loadSetupProgress)
  const [step, setStep] = useState<SetupStep>(saved?.step ?? "welcome")
  const [chosen, setChosen] = useState<SetupKind[]>(saved?.chosen ?? [])
  const [folders, setFolders] = useState<Folders>(saved?.folders ?? {})
  const [options, setOptions] = useState(saved?.options ?? {})
  // A library the server turned down at the end: shown on its kind's page.
  const [refused, setRefused] = useState<{ type: SetupKind; error: ApiError }>()

  useEffect(() => {
    const userId = queryClient.getQueryData(meQuery.queryKey)?.id ?? null
    saveSetupProgress({ userId, step, chosen, folders, options })
  }, [queryClient, step, chosen, folders, options])

  const kinds = KINDS.filter((k) => chosen.includes(k.type))
  // A page starts with the choices of the page before it: whoever doesn't want TMDB says so once.
  const optionsOf = (type: SetupKind) => {
    const upTo = kinds.slice(0, kinds.findIndex((k) => k.type === type) + 1)
    const last = upTo.findLast((k) => options[k.type])
    return (last && options[last.type]) ?? DEFAULT_LIBRARY_OPTIONS
  }
  const steps: SetupStep[] = [
    "welcome",
    "account",
    "media",
    ...kinds.map((k) => k.type),
    "ready",
  ]
  const at = steps.indexOf(step)
  // The last folder of the pages before: most people keep all their media in one place, so Browse opens there.
  const near = steps
    .slice(0, at)
    .flatMap((s) => cleaned(folders[s as SetupKind] ?? []))
    .at(-1)
  const next = () => setStep(steps[at + 1])
  const back = () => setStep(steps[at - 1])

  if (step === "welcome") return <WelcomeStep onNext={next} />
  if (step === "account") return <AccountStep onBack={back} onNext={next} />
  if (step === "media")
    return <MediaStep chosen={chosen} onChange={setChosen} onNext={next} />
  if (step === "ready")
    return (
      <ReadyStep
        kinds={kinds}
        folders={folders}
        optionsOf={optionsOf}
        onBack={back}
        onRefused={(type, error) => {
          setRefused({ type, error })
          setStep(type)
        }}
      />
    )
  return (
    <FoldersStep
      key={step}
      kind={KINDS.find((k) => k.type === step)!}
      folders={folders[step]}
      near={near}
      options={optionsOf(step)}
      onOptionsChange={(changed) =>
        setOptions((all) => ({ ...all, [step]: changed }))
      }
      error={refused?.type === step ? refused.error : undefined}
      onChange={(list) => {
        setRefused(undefined)
        setFolders((all) => ({ ...all, [step]: list }))
      }}
      onBack={back}
      onNext={next}
      // As if it was never chosen.
      onSkip={() => {
        setRefused(undefined)
        setChosen((all) => all.filter((type) => type !== step))
        setFolders((all) => ({ ...all, [step]: undefined }))
        setOptions((all) => ({ ...all, [step]: undefined }))
        next()
      }}
    />
  )
}

function BackButton({
  onBack,
  disabled,
}: {
  onBack: () => void
  disabled?: boolean
}) {
  return (
    <Button
      type="button"
      size="lg"
      variant="ghost"
      onClick={onBack}
      disabled={disabled}
    >
      Back
    </Button>
  )
}

function NextButton({
  label = "Next",
  pending,
  disabled,
  autoFocus,
}: {
  label?: string
  pending?: boolean
  disabled?: boolean
  autoFocus?: boolean
}) {
  return (
    <Button
      type="submit"
      size="lg"
      className="min-w-20"
      disabled={disabled || pending}
      autoFocus={autoFocus}
    >
      {pending && <Spinner data-icon="inline-start" />}
      {label}
    </Button>
  )
}

/** The apps and their stores; one without a `url` isn't in its store yet. */
const APPS: {
  label: string
  store: string
  icon: typeof AppStoreIcon
  url?: string
}[] = [
  { label: "iPhone", store: "App Store", icon: AppStoreIcon },
  { label: "Android", store: "Google Play", icon: PlayStoreIcon },
  {
    label: "Xbox",
    store: "Microsoft Store",
    icon: TvLayoutIcon,
    url: "https://apps.microsoft.com/detail/9PP75K0WPTL7",
  },
]

function WelcomeStep({ onNext }: { onNext: () => void }) {
  return (
    <SetupWindow
      title="Welcome to StroopwafelCast"
      onSubmit={onNext}
      footer={<NextButton autoFocus />}
    >
      <p>Thank you for installing StroopwafelCast!</p>
      <p>
        StroopwafelCast is a free and open-source media server that you run
        yourself. It plays your movies, TV shows and music, live TV and radio,
        on a computer, a phone or a TV. Everyone at home gets their own account,
        with their own watch history, favourites and playlists.
      </p>
      <p>
        StroopwafelCast is still in its early days of development. Did you find
        a bug? Please{" "}
        <a
          href="https://github.com/StroopwafelCast/stroopwafelcast/issues"
          target="_blank"
          rel="noopener"
          className="underline underline-offset-2"
        >
          create an issue on GitHub
        </a>
        , so it can be fixed.
      </p>
      <ul className="mt-auto grid gap-2 pt-2 sm:grid-cols-3">
        {APPS.map((app) => {
          const content = (
            <>
              <Icon icon={app.icon} className="size-5 shrink-0" />
              <span className="flex flex-col text-xs/tight">
                <span className="text-muted-foreground">{app.label}</span>
                <span className="font-medium">
                  {app.store}
                  {!app.url && " (soon)"}
                </span>
              </span>
            </>
          )
          const box = "flex h-11 items-center gap-2.5 rounded-md border px-3"
          return (
            <li key={app.label}>
              {app.url ? (
                <a
                  href={app.url}
                  target="_blank"
                  rel="noopener"
                  className={`${box} hover:bg-muted/50`}
                >
                  {content}
                </a>
              ) : (
                <div className={`${box} opacity-50`}>{content}</div>
              )}
            </li>
          )
        })}
      </ul>
    </SetupWindow>
  )
}

const MIN_PASSWORD = 12

function Rule({ met, children }: { met: boolean; children: string }) {
  return (
    <li
      className={`flex items-center gap-1.5 ${met ? "text-emerald-500" : "text-muted-foreground"}`}
    >
      <Icon icon={met ? CheckIcon : CloseIcon} className="size-3.5" />
      {children}
    </li>
  )
}

function AccountStep({
  onBack,
  onNext,
}: {
  onBack: () => void
  onNext: () => void
}) {
  const queryClient = useQueryClient()
  // Away from home, setup takes the code the server writes to its log (docs/sign-in-security.md).
  const away = useQuery(setupStatusQuery).data?.atHome === false
  const [setupCode, setSetupCode] = useState("")
  const [username, setUsername] = useState("")
  const [password, setPassword] = useState("")
  const [confirm, setConfirm] = useState("")
  const [error, setError] = useState<ApiError | string | null>(null)
  const [pending, setPending] = useState(false)

  const longEnough = password.length >= MIN_PASSWORD
  const same = !!password && password === confirm
  const complete = !!username.trim() && longEnough && same

  const submit = async () => {
    setPending(true)
    setError(null)
    try {
      const me = await unwrap(
        fetchClient.POST("/api/setup", {
          body: {
            username,
            password,
            timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
            setupCode: away ? setupCode : undefined,
          },
        })
      )
      setSession(queryClient, me)
      onNext()
    } catch (err) {
      setError(err instanceof ApiError ? err : "Setup failed.")
      setPending(false)
    }
  }

  const apiError = error instanceof ApiError ? error : null
  return (
    <SetupWindow
      title="Your account"
      onSubmit={() => void submit()}
      footer={
        <>
          <BackButton onBack={onBack} disabled={pending} />
          <NextButton pending={pending} disabled={!complete} />
        </>
      }
    >
      <p>
        Create the account you sign in with. It&apos;s the administrator: it can
        change settings and add accounts for other people.
      </p>
      <FieldGroup className="max-w-sm gap-3">
        {away && (
          <Field
            data-invalid={!!apiError?.fieldError("setupCode") || undefined}
          >
            <FieldLabel htmlFor="setup-code">Setup code</FieldLabel>
            <Input
              id="setup-code"
              autoComplete="off"
              autoCapitalize="characters"
              autoCorrect="off"
              spellCheck={false}
              autoFocus
              value={setupCode}
              onChange={(e) => setSetupCode(e.target.value)}
              required
            />
            <FieldDescription>From the server&apos;s log.</FieldDescription>
            <FieldError>{apiError?.fieldError("setupCode")}</FieldError>
          </Field>
        )}
        <Field data-invalid={!!apiError?.fieldError("username") || undefined}>
          <FieldLabel htmlFor="username">Username</FieldLabel>
          <Input
            id="username"
            autoComplete="off"
            autoCapitalize="none"
            autoCorrect="off"
            spellCheck={false}
            autoFocus={!away}
            value={username}
            onChange={(e) => setUsername(e.target.value)}
            required
          />
          <FieldError>{apiError?.fieldError("username")}</FieldError>
        </Field>
        <Field data-invalid={!!apiError?.fieldError("password") || undefined}>
          <FieldLabel htmlFor="password">Password</FieldLabel>
          <Input
            id="password"
            type="password"
            autoComplete="new-password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            required
          />
          <FieldError>{apiError?.fieldError("password")}</FieldError>
        </Field>
        <Field>
          <FieldLabel htmlFor="confirm">Confirm password</FieldLabel>
          <Input
            id="confirm"
            type="password"
            autoComplete="new-password"
            value={confirm}
            onChange={(e) => setConfirm(e.target.value)}
            required
          />
        </Field>
        <ul className="flex flex-col gap-0.5 text-xs">
          <Rule met={longEnough}>{`At least ${MIN_PASSWORD} characters`}</Rule>
          <Rule met={same}>Passwords match</Rule>
        </ul>
        {typeof error === "string" && <FieldError>{error}</FieldError>}
        {apiError && !apiError.problem?.errors && (
          <FieldError>{apiError.message}</FieldError>
        )}
      </FieldGroup>
    </SetupWindow>
  )
}

function MediaStep({
  chosen,
  onChange,
  onNext,
}: {
  chosen: SetupKind[]
  onChange: (chosen: SetupKind[]) => void
  onNext: () => void
}) {
  // No Back: the account is there now.
  return (
    <SetupWindow
      title="Your media"
      onSubmit={onNext}
      footer={<NextButton label={chosen.length ? "Next" : "Skip"} />}
    >
      <p>Which files do you have?</p>
      <div className="flex max-w-sm flex-col gap-2">
        {KINDS.map((k) => (
          <label
            key={k.type}
            className="flex h-12 cursor-pointer items-center gap-3 rounded-md border px-3 font-medium hover:bg-muted/50 has-data-checked:border-primary has-data-checked:bg-primary/5"
          >
            <Icon icon={k.icon} className="size-5 text-muted-foreground" />
            <span className="flex-1">{k.label}</span>
            <Checkbox
              checked={chosen.includes(k.type)}
              onCheckedChange={(on) =>
                onChange(
                  on
                    ? [...chosen, k.type]
                    : chosen.filter((type) => type !== k.type)
                )
              }
            />
          </label>
        ))}
      </div>
    </SetupWindow>
  )
}

/** As the server keeps them: trimmed, without empty ones and doubles. */
function cleaned(folders: string[]) {
  return [...new Set(folders.map((f) => f.trim()).filter(Boolean))]
}

function FoldersStep({
  kind,
  folders,
  near,
  options,
  error,
  onChange,
  onOptionsChange,
  onBack,
  onNext,
  onSkip,
}: {
  kind: Kind
  folders?: string[]
  near?: string
  options: LibraryOptions
  error?: ApiError
  onChange: (folders: string[]) => void
  onOptionsChange: (options: LibraryOptions) => void
  onBack: () => void
  onNext: () => void
  onSkip: () => void
}) {
  const usual = useUsualFolder(folders ? undefined : kind.type)
  const example = useFolderExample(kind.type)
  const rows = folders ?? [usual ?? ""]
  const list = cleaned(rows)
  const [checking, setChecking] = useState(false)
  const [failed, setFailed] = useState(false)
  // Open when there's something to see: a choice made here before, or on the page before this one.
  const [showOptions, setShowOptions] = useState(
    () => JSON.stringify(options) !== JSON.stringify(DEFAULT_LIBRARY_OPTIONS)
  )

  // A folder that isn't there keeps the page open; its field says what's wrong.
  const submit = async () => {
    if (!list.length) return onSkip()
    setChecking(true)
    setFailed(false)
    try {
      const checks = await Promise.all(
        list.map((path) =>
          unwrap(
            fetchClient.POST("/api/libraries/validate-path", { body: { path } })
          )
        )
      )
      if (!checks.every((c) => c.isValid)) return
      onChange(list)
      onNext()
    } catch {
      setFailed(true)
    } finally {
      setChecking(false)
    }
  }

  return (
    <SetupWindow
      title={kind.title}
      onSubmit={() => void submit()}
      footer={
        <>
          <BackButton onBack={onBack} disabled={checking} />
          <NextButton
            label={list.length ? "Next" : "Skip"}
            pending={checking}
          />
        </>
      }
    >
      <p>{kind.question}</p>
      <div className="flex flex-col gap-2">
        {rows.map((path, i) => (
          <PathInput
            key={i}
            value={path}
            near={cleaned(rows.slice(0, i)).at(-1) ?? near}
            placeholder={example}
            serverError={error?.fieldError(
              `paths[${list.indexOf(path.trim())}]`
            )}
            onChange={(value) =>
              onChange(rows.map((r, j) => (j === i ? value : r)))
            }
            onRemove={
              rows.length > 1
                ? () => onChange(rows.filter((_, j) => j !== i))
                : undefined
            }
          />
        ))}
        <Button
          type="button"
          variant="ghost"
          size="sm"
          className="self-start"
          onClick={() => onChange([...rows, ""])}
        >
          <Icon icon={AddIcon} data-icon="inline-start" />
          Add another folder
        </Button>
        <FieldError>
          {failed
            ? "The server didn't answer. Try again."
            : (error?.fieldError("paths") ??
              error?.fieldError("name") ??
              (error && !error.problem?.errors ? error.message : undefined))}
        </FieldError>
      </div>
      <div className="flex flex-col gap-4">
        <Button
          type="button"
          variant="ghost"
          size="sm"
          className="self-start"
          aria-expanded={showOptions}
          onClick={() => setShowOptions(!showOptions)}
        >
          <Icon
            icon={ChevronRightIcon}
            data-icon="inline-start"
            className={showOptions ? "rotate-90" : undefined}
          />
          Options
        </Button>
        {showOptions && (
          <FieldGroup className="gap-4">
            <LibraryMetadataOptions
              type={kind.type}
              options={options}
              onChange={onOptionsChange}
            />
            <LibraryAdvancedOptions
              type={kind.type}
              options={options}
              onChange={onOptionsChange}
              paths={list}
            />
          </FieldGroup>
        )}
      </div>
    </SetupWindow>
  )
}

function ReadyStep({
  kinds,
  folders,
  optionsOf,
  onBack,
  onRefused,
}: {
  kinds: Kind[]
  folders: Folders
  optionsOf: (type: SetupKind) => LibraryOptions
  onBack: () => void
  onRefused: (type: SetupKind, error: ApiError) => void
}) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string>()

  const finish = async () => {
    setSaving(true)
    setError(undefined)
    try {
      // What's there already: a try before this one can have saved some of them.
      const { data: existing } = await fetchClient.GET("/api/libraries")
      for (const k of kinds) {
        if (existing?.some((l) => l.type === k.type)) continue
        try {
          await unwrap(
            fetchClient.POST("/api/libraries", {
              body: {
                name: k.label,
                type: k.type,
                paths: folders[k.type] ?? [],
                ...optionsOf(k.type),
              },
            })
          )
        } catch (err) {
          if (!(err instanceof ApiError)) throw err
          onRefused(k.type, err)
          return
        }
      }
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/libraries"],
      })
      void queryClient.invalidateQueries({ queryKey: ["get", "/api/scans"] })
      clearSetupProgress()
      firstScans.started = kinds.length > 0
      await navigate({ to: "/" })
    } catch {
      setError("The server didn't answer. Try again.")
      setSaving(false)
    }
  }

  return (
    <SetupWindow
      title="Ready"
      onSubmit={() => void finish()}
      footer={
        <>
          <BackButton onBack={onBack} disabled={saving} />
          <NextButton label="Finish" pending={saving} autoFocus />
        </>
      }
    >
      {kinds.length ? (
        <>
          <ul className="flex flex-col divide-y rounded-md border">
            {kinds.map((k) => (
              <li key={k.type} className="flex items-start gap-3 px-3 py-2">
                <Icon
                  icon={k.icon}
                  className="mt-0.5 size-5 shrink-0 text-muted-foreground"
                />
                <div className="min-w-0">
                  <div className="font-medium">{k.label}</div>
                  {folders[k.type]?.map((f) => (
                    <div
                      key={f}
                      className="font-mono text-xs break-all text-muted-foreground"
                    >
                      {f}
                    </div>
                  ))}
                </div>
              </li>
            ))}
          </ul>
          <p>
            StroopwafelCast now goes through your folders
            {kinds.some((k) => optionsOf(k.type).fetchFromInternet) &&
              " and gets pictures and descriptions"}
            . That can take a while, but you can start watching right away.
          </p>
        </>
      ) : (
        <p>
          Your account is ready. You can add your media later, in Administration
          → Libraries.
        </p>
      )}
      <FieldError>{error}</FieldError>
    </SetupWindow>
  )
}
