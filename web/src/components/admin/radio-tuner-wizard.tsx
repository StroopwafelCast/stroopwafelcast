import { type ReactNode, useRef, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import {
  ApiError,
  fetchClient,
  unwrap,
  type AntennaBand,
  type RadioTuner,
} from "@/api/client"
import {
  radioAntennaQuery,
  radioDevicesQuery,
  radioSourcesQuery,
} from "@/api/queries"
import {
  type Antenna,
  AntennaDrawing,
} from "@/components/admin/antenna-drawing"
import { ScanView } from "@/components/admin/radio-scan-view"
import { Icon } from "@/components/icon"
import { SignalBars } from "@/components/live/signal-bars"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Field, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { RadioGroup, RadioGroupItem } from "@/components/ui/radio-group"
import { Spinner } from "@/components/ui/spinner"
import { AlertIcon, CheckIcon, RadioIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

type Bands = "both" | "dab" | "fm"
type Step = "stick" | "server" | "bands" | "antenna" | "place" | "scan"

const BANDS: Record<Bands, string> = {
  both: "DAB+ and FM",
  dab: "DAB+",
  fm: "FM",
}

const BANDS_TEXT: Record<Bands, string> = {
  both: "A station on both plays DAB+ when that comes in well, and FM otherwise.",
  dab: "Digital: clear sound, logos and song titles. A weak signal drops out.",
  fm: "Analogue: a weak signal still plays, with some hiss.",
}

/**
 * Administration → Radio → Add ▾ → RTL-SDR stick or RTL-TCP server: the stick or the
 * address, the bands, the antenna, placing it with a live signal, the scan. With `tuner` (its Antenna setup): from the
 * antenna on, then a new scan; with `scan` too, from the list of a scan that was started.
 */
export function RadioTunerWizard({
  tuner,
  scan: scanned = false,
  server = false,
  onClose,
}: {
  tuner?: RadioTuner
  scan?: boolean
  /** Adds an RTL-TCP server instead of a stick in this server. */
  server?: boolean
  onClose: () => void
}) {
  const queryClient = useQueryClient()
  // Also for a server: it says when DAB+ can't be decoded here.
  const devices = useQuery({ ...radioDevicesQuery(), enabled: !tuner })
  const [step, setStep] = useState<Step>(
    scanned ? "scan" : tuner ? "antenna" : server ? "server" : "stick"
  )
  const [added, setAdded] = useState<string | null>(tuner?.id ?? null)
  const [picked, setPicked] = useState<string | null>(null)
  const [address, setAddress] = useState("")
  const [name, setName] = useState(server ? "RTL-TCP" : "RTL-SDR")
  const [pickedBands, setPickedBands] = useState<Bands>("both")
  const [antenna, setAntenna] = useState<Antenna | null>(null)

  // Whether rtl_tcp answers there: checked on leaving the field, and by Next when that hasn't happened or failed.
  const connect = useMutation({
    mutationFn: (address: string) =>
      unwrap(
        fetchClient.POST("/api/radio/tuners/network", { body: { address } })
      ),
  })
  // Next was pressed while it was still checking (its click also leaves the field): go on once it answers.
  const goOn = useRef(false)
  function check() {
    if (!address.trim() || connect.isPending || connect.isSuccess) return
    // These run for the last check only, so not for an address changed since.
    connect.mutate(address.trim(), {
      onSuccess: () => goOn.current && setStep("bands"),
      onError: () => (goOn.current = false),
    })
  }

  const list = devices.data?.devices ?? []
  const free = list.filter((d) => !d.added)
  const choice = picked ?? (free.length === 1 ? free[0].key : null)
  const deviceKey =
    tuner?.deviceKey ?? (server ? (connect.data?.key ?? null) : choice)
  const dabProblem = tuner ? null : devices.data?.dabProblem
  const bands: Bands = tuner
    ? tuner.fm && tuner.dab
      ? "both"
      : tuner.dab
        ? "dab"
        : "fm"
    : dabProblem
      ? "fm"
      : pickedBands
  const fm = bands !== "dab"
  const dab = bands !== "fm"

  const scan = useMutation({
    mutationFn: async () => {
      if (added) {
        await unwrap(
          fetchClient.POST("/api/radio/tuners/{id}/scan", {
            params: { path: { id: added } },
          })
        )
        return added
      }
      const created = await unwrap(
        fetchClient.POST("/api/radio/tuners", {
          body: { name: name.trim(), deviceKey, fm, dab },
        })
      )
      return created.id
    },
    onSuccess: async (id) => {
      setAdded(id)
      // The top bar shows the scan right away.
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/tasks"],
      })
      // The scan view must not see the state from before this scan.
      await queryClient.refetchQueries({
        queryKey: radioSourcesQuery().queryKey,
      })
      setStep("scan")
    },
  })

  if (step === "scan" && added)
    return (
      <ScanView
        tunerId={added}
        onClose={onClose}
        onAdjust={() => setStep(antenna ? "place" : "antenna")}
      />
    )

  // Once added, the stick and its bands are set (Edit changes them).
  const steps: Step[] = added
    ? ["antenna", "place"]
    : [server ? "server" : "stick", "bands", "antenna", "place"]
  const at = steps.indexOf(step)
  const ready = {
    stick: !!choice && !!name.trim(),
    server: !!address.trim() && !!name.trim(),
    bands: true,
    antenna: !!antenna,
    place: !scan.isPending,
    scan: false,
  }[step]
  const title = {
    stick: "Add RTL-SDR stick",
    server: "Add RTL-TCP server",
    bands: "What do you want to receive?",
    antenna: "Which antenna do you have?",
    place: "Place the antenna",
    scan: "",
  }[step]
  const error = scan.error
    ? problemOf(scan.error, "Couldn't start the scan")
    : null

  const nameField = (
    <Field>
      <FieldLabel htmlFor="radio-tuner-name">Name</FieldLabel>
      <Input
        id="radio-tuner-name"
        value={name}
        maxLength={128}
        onChange={(e) => setName(e.target.value)}
      />
    </Field>
  )

  return (
    <form
      className="contents"
      data-testid={`radio-step-${step}`}
      onSubmit={(e) => {
        e.preventDefault()
        if (!ready) return
        if (step === "place") scan.mutate()
        else if (step === "server" && !connect.isSuccess) {
          goOn.current = true
          check()
        } else setStep(steps[at + 1])
      }}
    >
      <DialogHeader>
        <DialogTitle>{title}</DialogTitle>
        <DialogDescription className="tabular-nums">
          Step {at + 1} of {steps.length}
        </DialogDescription>
      </DialogHeader>

      {/* As tall on every step, so the buttons stay put; it scrolls on a small phone. */}
      <div className="-m-1 flex max-h-[calc(100dvh-13rem)] flex-col gap-4 overflow-y-auto p-1 sm:min-h-72">
        {step === "stick" && (
          <>
            <Choices label="RTL-SDR stick" value={choice} onChange={setPicked}>
              {list.map((d) => {
                const model = /^RTL-SDR \((.+)\)$/.exec(d.name)?.[1]
                return (
                  <Choice
                    key={d.key}
                    value={d.key}
                    picture={
                      <Icon
                        icon={RadioIcon}
                        className="size-5 text-muted-foreground"
                      />
                    }
                    title={model ? "RTL-SDR stick" : d.name}
                    text={model}
                    disabled={d.added}
                    badge={d.added ? "Added" : "USB · plugged in"}
                  />
                )
              })}
              {list.length === 0 && (
                <div
                  className="flex min-h-14 items-center gap-3 rounded-md border border-dashed px-3 text-xs text-muted-foreground"
                  data-testid="no-radio-tuners"
                >
                  <Spinner className="size-3 shrink-0" />
                  {devices.isPending
                    ? "Looking for RTL-SDR sticks…"
                    : (devices.data?.problem ??
                      "Plug an RTL-SDR stick into the server, and it shows here.")}
                </div>
              )}
            </Choices>
            {list.find((d) => d.key === choice)?.usb3 && (
              <p
                role="status"
                data-testid="usb3-port"
                className="flex gap-1.5 text-xs text-amber-600 dark:text-amber-400"
              >
                <Icon icon={AlertIcon} className="mt-0.5 size-3 shrink-0" />
                This stick is in a USB 3 port, which can weaken the signal. Move
                it to a USB 2 port, or use a USB extension cable.
              </p>
            )}
            {nameField}
          </>
        )}

        {step === "server" && (
          <>
            <ol className="flex list-decimal flex-col gap-2 pl-4 text-xs marker:text-muted-foreground">
              <li>
                <span className="font-medium">
                  Install <code>rtl-sdr</code> on that device
                </span>
                <span className="block text-muted-foreground">
                  On Debian, Ubuntu or a Raspberry Pi:{" "}
                  <code>sudo apt install rtl-sdr</code>
                </span>
              </li>
              <li>
                <span className="font-medium">
                  Plug the stick in, and run <code>rtl_tcp -a 0.0.0.0</code>
                </span>
                <span className="block text-muted-foreground">
                  It has no password, so use it only in your home network.
                </span>
              </li>
              <li>
                <span className="font-medium">Use a network cable</span>
                <span className="block text-muted-foreground">
                  It sends about 33 Mbit/s while someone listens. Wi-Fi often
                  can&apos;t keep that up.
                </span>
              </li>
            </ol>
            <Field data-invalid={connect.isError || undefined}>
              <div className="flex items-center justify-between gap-2">
                <FieldLabel htmlFor="radio-tuner-address">Address</FieldLabel>
                <span
                  role="status"
                  className="flex items-center gap-1 text-xs text-muted-foreground"
                >
                  {connect.isPending && (
                    <>
                      <Spinner className="size-3" /> Connecting…
                    </>
                  )}
                  {connect.isSuccess && (
                    <span className="flex items-center gap-1 text-emerald-600 dark:text-emerald-500">
                      <Icon icon={CheckIcon} className="size-3" /> Connected
                    </span>
                  )}
                </span>
              </div>
              <Input
                id="radio-tuner-address"
                value={address}
                autoFocus
                autoCapitalize="none"
                autoCorrect="off"
                spellCheck={false}
                onChange={(e) => {
                  setAddress(e.target.value)
                  goOn.current = false
                  connect.reset()
                }}
                // Not again after an error: it would vanish, and move Next from under a click.
                onBlur={() => !connect.isError && check()}
              />
              {connect.isError && (
                <FieldError>
                  {problemOf(connect.error, "Couldn't connect")}
                </FieldError>
              )}
            </Field>
            {nameField}
          </>
        )}

        {step === "bands" && (
          <>
            <Choices
              label="Bands"
              value={bands}
              onChange={(b) => setPickedBands(b as Bands)}
            >
              {(["both", "dab", "fm"] as const).map((b) => (
                <Choice
                  key={b}
                  value={b}
                  title={BANDS[b]}
                  text={BANDS_TEXT[b]}
                  badge={b === "both" ? "Most stations" : undefined}
                  disabled={!!dabProblem && b !== "fm"}
                />
              ))}
            </Choices>
            {dabProblem && (
              <p className="text-xs text-muted-foreground">{dabProblem}</p>
            )}
          </>
        )}

        {step === "antenna" && (
          <Choices
            label="Antenna"
            value={antenna}
            onChange={(a) => setAntenna(a as Antenna)}
          >
            <Choice
              value="dipole"
              picture={<AntennaDrawing antenna="dipole" className="size-12" />}
              title="Dipole"
              text="Two arms that slide out. Comes with many RTL-SDR kits, and works well for DAB+ and FM."
            />
            <Choice
              value="whip"
              picture={<AntennaDrawing antenna="whip" className="size-12" />}
              title="Small antenna"
              text="One short rod, often with a magnetic foot. Gets the strong stations."
            />
            <Choice
              value="dedicated"
              picture={
                <AntennaDrawing antenna="dedicated" className="size-12" />
              }
              title={`${bands === "both" ? "DAB+/FM" : BANDS[bands]} antenna`}
              text="Made for radio, indoors or on the roof. Gets the most stations."
            />
            <Choice
              value="unsure"
              picture={<AntennaDrawing antenna="unsure" className="size-12" />}
              title="Not sure"
              text="No problem: we just try it, and see what it picks up."
            />
          </Choices>
        )}

        {step === "place" && antenna && deviceKey && (
          <>
            <div className="flex gap-4">
              <AntennaDrawing
                antenna={antenna}
                flat={bands === "fm"}
                length={armLength(bands)}
                className="size-28 sm:size-44"
              />
              <ol className="flex list-decimal flex-col gap-2 pl-4 text-xs marker:text-muted-foreground">
                {placing(antenna, bands).map(([text, why]) => (
                  <li key={text}>
                    <span className="font-medium">{text}</span>
                    <span className="block text-muted-foreground">{why}</span>
                  </li>
                ))}
              </ol>
            </div>
            <Meter deviceKey={deviceKey} fm={fm} dab={dab} />
          </>
        )}
      </div>

      {error && <FieldError>{error}</FieldError>}
      <DialogFooter>
        {at > 0 ? (
          <Button
            type="button"
            variant="ghost"
            onClick={() => {
              scan.reset()
              goOn.current = false
              setStep(steps[at - 1])
            }}
          >
            Back
          </Button>
        ) : (
          <Button type="button" variant="ghost" onClick={onClose}>
            Cancel
          </Button>
        )}
        <Button type="submit" disabled={!ready}>
          {scan.isPending && <Spinner data-icon="inline-start" />}
          {step === "place" ? "Scan for stations" : "Next"}
        </Button>
      </DialogFooter>
    </form>
  )
}

function problemOf(error: unknown, fallback: string) {
  if (!(error instanceof ApiError)) return fallback
  return Object.values(error.problem?.errors ?? {})[0]?.[0] ?? error.message
}

/** A quarter wave: 207 MHz (the middle of DAB+'s band) or 98 MHz. Both: DAB+'s, which stops when weak; FM only hisses. */
function armLength(bands: Bands) {
  return bands === "fm" ? "73 cm" : "34 cm"
}

/** What to do, and why. */
function placing(antenna: Antenna, bands: Bands): [string, string][] {
  const length = armLength(bands)
  const window: [string, string] = [
    "Put it by a window, away from computers",
    "Walls weaken the signal. Electronics and chargers add noise.",
  ]
  switch (antenna) {
    case "dipole":
      return bands === "fm"
        ? [
            [
              `Slide both arms out to ${length}`,
              "Measure from the middle. Too short? As far as they go.",
            ],
            [
              "Point them left and right, in one line",
              "It receives best from the front and back, so turn it too.",
            ],
            window,
            ["Still weak? Try it upright", "Some transmitters send that way."],
          ]
        : [
            [
              `Slide both arms out to ${length}`,
              bands === "both"
                ? "Measure from the middle. This fits DAB+, and FM comes in with it too."
                : "Measure from the middle to the tip.",
            ],
            [
              "Point one straight up and one straight down",
              "DAB+ is sent upright, so the antenna must be upright too.",
            ],
            [
              "Lead the cable away sideways",
              "Next to the arms, it weakens the signal.",
            ],
            window,
          ]
    case "whip":
      return [
        [
          "Stand it upright on something metal",
          "A baking tray works: the metal is the other half of the antenna.",
        ],
        [
          `If it slides out, make it ${length} long`,
          "A fixed short rod is fine for strong stations.",
        ],
        window,
      ]
    case "unsure":
      return [
        [
          "Connect it to the stick, and stand it upright",
          "That is right for most antennas.",
        ],
        window,
        [
          "Try a few places and directions",
          "Keep the one with the strongest signal. The scan then shows what you can receive.",
        ],
      ]
    case "dedicated":
      return [
        [
          "Connect it to the stick",
          "The stick has a small plug, so you may need an adapter.",
        ],
        [
          bands === "fm"
            ? "Put it as high as you can"
            : "Put it upright, as high as you can",
          "Outside is best, then by a window.",
        ],
        [
          "If it has an amplifier, plug that in",
          "Without power, it can block the signal.",
        ],
      ]
  }
}

function Choices({
  label,
  value,
  onChange,
  children,
}: {
  label: string
  value: string | null
  onChange: (value: string) => void
  children: ReactNode
}) {
  return (
    <RadioGroup
      aria-label={label}
      value={value}
      onValueChange={(v) => onChange(v as string)}
      className="gap-2"
    >
      {children}
    </RadioGroup>
  )
}

/** A card with a radio button, like the setup wizard's media cards. */
function Choice({
  value,
  picture,
  title,
  text,
  badge,
  disabled,
}: {
  value: string
  picture?: ReactNode
  title: string
  text?: string
  badge?: string
  disabled?: boolean
}) {
  return (
    <label
      className={cn(
        "flex min-h-14 items-center gap-3 rounded-md border px-3 py-2 text-xs has-data-checked:border-primary has-data-checked:bg-primary/5",
        disabled
          ? "cursor-not-allowed opacity-60"
          : "cursor-pointer hover:bg-muted/50"
      )}
    >
      {picture}
      <span className="min-w-0 flex-1">
        <span className="flex items-center gap-2 font-medium">
          {title}
          {badge && <Badge variant="outline">{badge}</Badge>}
        </span>
        {text && <span className="block text-muted-foreground">{text}</span>}
      </span>
      <RadioGroupItem value={value} disabled={disabled} />
    </label>
  )
}

/** The signal now, while the antenna is moved: the strongest FM station and the two best DAB+ channels. */
function Meter({
  deviceKey,
  fm,
  dab,
}: {
  deviceKey: string
  fm: boolean
  dab: boolean
}) {
  const reading = useQuery(radioAntennaQuery(deviceKey, fm, dab))
  const problem =
    reading.data?.problem ??
    (reading.isError ? "Couldn't read the signal" : null)
  return (
    <div className="flex flex-col gap-2">
      <p className="flex flex-wrap justify-between gap-x-4 text-xs">
        <span className="font-medium">Signal now</span>
        <span className="text-muted-foreground">
          Move the antenna a little and wait a second. The line marks the best
          so far.
        </span>
      </p>
      <div
        className={cn(
          "flex flex-col justify-center gap-2 rounded-md border p-3 text-xs",
          dab && "min-h-18" // room for its second channel
        )}
        data-testid="antenna-meter"
      >
        {problem ? (
          <p className="flex items-center gap-1.5 text-muted-foreground">
            <Spinner className="size-3 shrink-0" />
            {problem}
          </p>
        ) : (
          reading.data?.bands.map((b) => <MeterBand key={b.band} band={b} />)
        )}
      </div>
    </div>
  )
}

const STRENGTH = ["No signal", "Weak", "Fair", "Good", "Excellent"]

function MeterBand({ band }: { band: AntennaBand }) {
  const name = band.band === "Dab" ? "DAB+" : "FM"
  if (band.signals.length === 0)
    return (
      <p className="flex items-center gap-1.5 text-muted-foreground tabular-nums">
        <Spinner className="size-3 shrink-0" />
        {band.missed
          ? `No ${name} yet, move the antenna`
          : `Looking for ${name}…`}
        <span className="ml-auto">{band.progress}%</span>
      </p>
    )
  return band.signals.map((s) => (
    <div key={s.label} className="flex items-center gap-2">
      <span className="w-18 shrink-0 tabular-nums">{s.label}</span>
      {/* Every dB moves it; the line marks the best so far. */}
      <span className="relative h-1.5 grow rounded-full bg-muted">
        <span
          className="absolute inset-y-0 left-0 rounded-full bg-primary"
          style={{ width: `${s.percent}%` }}
        />
        <span
          className="absolute -inset-y-0.5 w-0.5 -translate-x-1/2 rounded-full bg-foreground"
          style={{ left: `${s.bestPercent}%` }}
        />
      </span>
      <SignalBars level={s.signal} size="sm" />
      <span className="w-14 shrink-0 text-muted-foreground">
        {STRENGTH[s.signal.bars]}
      </span>
    </div>
  ))
}
