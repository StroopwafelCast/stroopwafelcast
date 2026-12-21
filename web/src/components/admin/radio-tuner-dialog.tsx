import { useState } from "react"
import { useMutation } from "@tanstack/react-query"
import { toast } from "sonner"
import { ApiError, fetchClient, unwrap, type RadioTuner } from "@/api/client"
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
import { Spinner } from "@/components/ui/spinner"

/**
 * Administration → Radio → Add ▾ → RTL-SDR stick: the wizard. With `tuner`: rename it or change its bands (a change of
 * bands scans again), or with `antenna` too, the wizard from its antenna on.
 */
export function RadioTunerDialog({
  open,
  tuner,
  antenna,
  server,
  onClose,
}: {
  open: boolean
  tuner?: RadioTuner
  antenna?: boolean
  /** Adds an RTL-TCP server, not a stick in this server. */
  server?: boolean
  onClose: () => void
}) {
  return (
    <Dialog open={open} onOpenChange={(o) => !o && onClose()}>
      <DialogContent
        className={tuner && !antenna ? "sm:max-w-md" : "sm:max-w-xl"}
      >
        {tuner && !antenna ? (
          <EditForm tuner={tuner} onDone={onClose} />
        ) : (
          open && (
            <RadioTunerWizard tuner={tuner} server={server} onClose={onClose} />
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
  onDone: () => void
}) {
  const [name, setName] = useState(tuner.name)
  const [fm, setFm] = useState(tuner.fm)
  const [dab, setDab] = useState(tuner.dab)
  const [address, setAddress] = useState(tuner.address ?? "")
  const save = useMutation({
    mutationFn: async () => {
      // Another address: rtl_tcp must answer there first.
      const moved =
        tuner.address && address.trim() !== tuner.address
          ? await unwrap(
              fetchClient.POST("/api/radio/tuners/network", {
                body: { address },
              })
            )
          : null
      return unwrap(
        fetchClient.PUT("/api/radio/tuners/{id}", {
          params: { path: { id: tuner.id } },
          body: { name, deviceKey: moved?.key ?? null, fm, dab },
        })
      )
    },
    onSuccess: () => {
      toast.success(
        fm !== tuner.fm || dab !== tuner.dab
          ? "Saved; scanning again…"
          : "Saved"
      )
      onDone()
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
