import { useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap, type RadioTuner } from "@/api/client"
import { type RadioProgram } from "@/components/admin/radio-servers"
import { RadioTunerWizard } from "@/components/admin/radio-tuner-wizard"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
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
import { Icon } from "@/components/icon"
import { Spinner } from "@/components/ui/spinner"
import { Switch } from "@/components/ui/switch"
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip"
import { InfoIcon } from "@/lib/icons"
import { closeScan } from "@/lib/open-scan"

/**
 * Administration → Radio → Add ▾ → RTL-SDR stick: the wizard. With `tuner`: rename it or change its bands (a change of
 * bands scans again), or with a `step` too, the wizard from there. A scan runs only while this is open.
 */
export function RadioTunerDialog({
  open,
  tuner,
  step,
  server,
  onScan,
  onClose,
}: {
  open: boolean
  tuner?: RadioTuner
  step?: "antenna" | "scan"
  /** Adds a radio that this program shares, not a stick in this server. */
  server?: RadioProgram
  /** The tuner scans again: show it. */
  onScan: (tuner: RadioTuner) => void
  onClose: () => void
}) {
  const edit = tuner && !step
  return (
    <Dialog
      open={open}
      // A click beside it must not throw a scan of minutes away.
      disablePointerDismissal={!edit}
      onOpenChange={(o) => {
        if (o) return
        closeScan("radio")
        onClose()
      }}
    >
      <DialogContent className={edit ? "sm:max-w-md" : "sm:max-w-xl"}>
        {edit ? (
          <EditForm
            tuner={tuner}
            onDone={(scans) => (scans ? onScan(tuner) : onClose())}
          />
        ) : (
          open && (
            <RadioTunerWizard
              key={step}
              tuner={tuner}
              scan={step === "scan"}
              server={server}
              onClose={onClose}
            />
          )
        )}
      </DialogContent>
    </Dialog>
  )
}

function Bands({
  fm,
  dab,
  onFm,
  onDab,
}: {
  fm: boolean
  dab: boolean
  onFm: (v: boolean) => void
  onDab: (v: boolean) => void
}) {
  return (
    <Field>
      <FieldLabel>Bands</FieldLabel>
      <div className="flex gap-4 text-xs">
        <label className="flex items-center gap-1.5">
          <Checkbox checked={fm} onCheckedChange={(v) => onFm(!!v)} />
          FM
        </label>
        <label className="flex items-center gap-1.5">
          <Checkbox checked={dab} onCheckedChange={(v) => onDab(!!v)} />
          DAB+
        </label>
      </div>
      <FieldDescription>
        A station on both (the same code) becomes one station: it plays DAB+
        when that comes in well, FM otherwise.
      </FieldDescription>
    </Field>
  )
}

function EditForm({
  tuner,
  onDone,
}: {
  tuner: RadioTuner
  /** With true when it scans again, for its other bands. */
  onDone: (scans: boolean) => void
}) {
  const [name, setName] = useState(tuner.name)
  const [fm, setFm] = useState(tuner.fm)
  const [dab, setDab] = useState(tuner.dab)
  const [alwaysOn, setAlwaysOn] = useState(tuner.alwaysOn)
  const [address, setAddress] = useState(tuner.address ?? "")
  const save = useMutation({
    mutationFn: async () => {
      // Another address: its program must answer there first.
      const moved =
        tuner.address && address.trim() !== tuner.address
          ? await unwrap(
              fetchClient.POST("/api/radio/tuners/network", {
                body: { address, program: tuner.program },
              })
            )
          : null
      return unwrap(
        fetchClient.PUT("/api/radio/tuners/{id}", {
          params: { path: { id: tuner.id } },
          body: { name, deviceKey: moved?.key ?? null, fm, dab, alwaysOn },
        })
      )
    },
    onSuccess: () => {
      toast.success("Saved")
      onDone(fm !== tuner.fm || dab !== tuner.dab)
    },
  })
  const error = save.error instanceof ApiError ? save.error : null
  return (
    <form
      className="contents"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <DialogHeader>
        <DialogTitle>Edit {tuner.name}</DialogTitle>
        <DialogDescription>{tuner.deviceName}</DialogDescription>
      </DialogHeader>
      <FieldGroup>
        <Field data-invalid={!!error?.fieldError("name") || undefined}>
          <FieldLabel htmlFor="radio-tuner-rename">Name</FieldLabel>
          <Input
            id="radio-tuner-rename"
            value={name}
            onChange={(e) => setName(e.target.value)}
            required
          />
          <FieldError>{error?.fieldError("name")}</FieldError>
        </Field>
        {tuner.address && (
          <Field data-invalid={!!error?.fieldError("address") || undefined}>
            <FieldLabel htmlFor="radio-tuner-moved">Address</FieldLabel>
            <Input
              id="radio-tuner-moved"
              value={address}
              autoCapitalize="none"
              autoCorrect="off"
              spellCheck={false}
              onChange={(e) => setAddress(e.target.value)}
              required
            />
            <FieldError>{error?.fieldError("address")}</FieldError>
          </Field>
        )}
        <Bands fm={fm} dab={dab} onFm={setFm} onDab={setDab} />
        {error?.fieldError("dab") && (
          <FieldError>{error.fieldError("dab")}</FieldError>
        )}
        <Field orientation="horizontal">
          <Switch
            id="radio-tuner-always-on"
            checked={alwaysOn}
            onCheckedChange={setAlwaysOn}
          />
          <Tooltip>
            <TooltipTrigger
              render={
                <FieldLabel
                  htmlFor="radio-tuner-always-on"
                  className="font-normal"
                />
              }
            >
              Always on
              <Icon
                icon={InfoIcon}
                className="size-3.5 text-muted-foreground"
              />
            </TooltipTrigger>
            <TooltipContent className="block">
              Stays on the last channel, so radio starts sooner. Other programs
              can't use the stick
              {tuner.program === "RtlTcp"
                ? ", and it always takes about 33 Mbit/s"
                : tuner.program && ", and it always uses the network"}
              .
            </TooltipContent>
          </Tooltip>
        </Field>
      </FieldGroup>
      <DialogFooter>
        <DialogClose render={<Button type="button" variant="ghost" />}>
          Cancel
        </DialogClose>
        <Button type="submit" disabled={save.isPending}>
          {save.isPending && <Spinner data-icon="inline-start" />}
          Save
        </Button>
      </DialogFooter>
    </form>
  )
}
