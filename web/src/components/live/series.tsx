import { useId, useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { ApiError, fetchClient, unwrap, type RecordingRule } from "@/api/client"
import { Icon } from "@/components/icon"
import { ChannelLogo } from "@/components/live/channel-logo"
import {
  invalidateRecordings,
  SeriesGlyph,
  useStopSeries,
} from "@/components/live/recording-actions"
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import {
  Field,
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
import { Switch } from "@/components/ui/switch"
import { formatWhen } from "@/lib/format"
import { CloseIcon, EditIcon } from "@/lib/icons"
import { useMe } from "@/lib/use-me"

/** Live TV → Recordings → Series: the shows recorded continuously, each with its options. */
export function SeriesSection({ rules }: { rules: RecordingRule[] }) {
  const me = useMe()
  const [editing, setEditing] = useState<RecordingRule | null>(null)
  const [stopping, setStopping] = useState<RecordingRule | null>(null)
  const stop = useStopSeries()
  return (
    <section className="flex flex-col gap-1 px-4 pt-3 pb-2">
      <h2 className="text-xs font-semibold text-muted-foreground">Series</h2>
      <ul className="flex flex-col" data-testid="series-rules">
        {rules.map((rule) => {
          const mayChange = rule.createdByMe || me.isAdmin
          return (
            <li
              key={rule.id}
              className="flex min-h-8 items-center gap-2 border-b py-0.5 text-xs last:border-b-0"
            >
              <SeriesGlyph active className="size-3.5 shrink-0" />
              <span className="min-w-0 flex-1 truncate font-medium">
                {rule.title}
              </span>
              {rule.anyChannel ? (
                <span className="shrink-0 text-muted-foreground">
                  Any channel
                </span>
              ) : rule.channelGone ? (
                <Badge variant="destructive" className="shrink-0">
                  Channel gone
                </Badge>
              ) : (
                <span className="flex shrink-0 items-center gap-1.5 text-muted-foreground">
                  <ChannelLogo
                    channel={{ name: rule.channelName, logo: rule.channelLogo }}
                    className="h-5 w-8"
                  />
                  <span className="hidden truncate sm:inline">
                    {rule.channelName}
                  </span>
                </span>
              )}
              <span className="hidden w-36 shrink-0 text-muted-foreground tabular-nums sm:inline">
                {rule.next
                  ? `Next ${formatWhen(rule.next)}`
                  : "Nothing scheduled"}
              </span>
              <span className="hidden w-20 shrink-0 text-right text-muted-foreground tabular-nums md:inline">
                {rule.recorded} recorded
              </span>
              {rule.createdBy && !rule.createdByMe && (
                <span className="hidden shrink-0 text-muted-foreground lg:inline">
                  {rule.createdBy}
                </span>
              )}
              {mayChange ? (
                <>
                  <Button
                    size="icon-sm"
                    variant="ghost"
                    title="Edit"
                    aria-label={`Edit the series ${rule.title}`}
                    onClick={() => setEditing(rule)}
                  >
                    <Icon icon={EditIcon} />
                  </Button>
                  <Button
                    size="icon-sm"
                    variant="ghost"
                    title="Stop series"
                    aria-label={`Stop the series ${rule.title}`}
                    onClick={() => setStopping(rule)}
                  >
                    <Icon icon={CloseIcon} />
                  </Button>
                </>
              ) : (
                <span className="w-14 shrink-0" />
              )}
            </li>
          )
        })}
      </ul>

      <RuleDialog
        rule={editing}
        onOpenChange={(open) => !open && setEditing(null)}
      />
      <AlertDialog
        open={!!stopping}
        onOpenChange={(open) => !open && setStopping(null)}
      >
        <AlertDialogContent size="sm">
          <AlertDialogHeader>
            <AlertDialogTitle>
              Stop recording {stopping?.title}?
            </AlertDialogTitle>
            <AlertDialogDescription>
              What it scheduled is cancelled. What it recorded stays.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={stop.isPending}
              onClick={() =>
                stopping &&
                stop.mutate(stopping.id, { onSuccess: () => setStopping(null) })
              }
            >
              {stop.isPending && <Spinner data-icon="inline-start" />}
              Stop series
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  )
}

const KEEP = ["all", "1", "3", "5", "10"]

function keepLabel(value: string) {
  return value === "all" ? "All recordings" : `The last ${value}`
}

/** A series' options: where, how many to keep, padding, and whether repeats are skipped. */
function RuleDialog({
  rule,
  onOpenChange,
}: {
  rule: RecordingRule | null
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={!!rule} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>{rule?.title}</DialogTitle>
        </DialogHeader>
        {rule && (
          <RuleForm
            key={rule.id}
            rule={rule}
            onSaved={() => onOpenChange(false)}
          />
        )}
      </DialogContent>
    </Dialog>
  )
}

function RuleForm({
  rule,
  onSaved,
}: {
  rule: RecordingRule
  onSaved: () => void
}) {
  const id = useId()
  const queryClient = useQueryClient()
  const [anyChannel, setAnyChannel] = useState(
    rule.anyChannel || rule.channelGone
  )
  const [keep, setKeep] = useState(
    rule.keepLast == null ? "all" : String(rule.keepLast)
  )
  const [before, setBefore] = useState(
    rule.paddingBeforeMinutes == null ? "" : String(rule.paddingBeforeMinutes)
  )
  const [after, setAfter] = useState(
    rule.paddingAfterMinutes == null ? "" : String(rule.paddingAfterMinutes)
  )
  const [skipRepeats, setSkipRepeats] = useState(rule.skipRepeats)
  const minutes = (value: string) =>
    value.trim() === "" ? null : Number(value)
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.PUT("/api/recordings/rules/{id}", {
          params: { path: { id: rule.id } },
          body: {
            anyChannel,
            keepLast: keep === "all" ? null : Number(keep),
            paddingBeforeMinutes: minutes(before),
            paddingAfterMinutes: minutes(after),
            skipRepeats,
          },
        })
      ),
    onSuccess: () => {
      invalidateRecordings(queryClient)
      onSaved()
    },
  })
  const error = save.error instanceof ApiError ? save.error : null
  const keepOptions = KEEP.includes(keep) ? KEEP : [...KEEP, keep]

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Field data-invalid={!!error?.fieldError("anyChannel") || undefined}>
          <FieldLabel htmlFor={`${id}-channel`}>Channel</FieldLabel>
          <Select
            value={anyChannel ? "any" : "this"}
            onValueChange={(value) => setAnyChannel(value === "any")}
          >
            <SelectTrigger id={`${id}-channel`} className="w-full">
              <SelectValue>
                {(v: string) =>
                  v === "any" ? "Any channel" : rule.channelName
                }
              </SelectValue>
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="this" disabled={rule.channelGone}>
                {rule.channelName}
              </SelectItem>
              <SelectItem value="any">Any channel</SelectItem>
            </SelectContent>
          </Select>
          <FieldError>{error?.fieldError("anyChannel")}</FieldError>
        </Field>
        <Field data-invalid={!!error?.fieldError("keepLast") || undefined}>
          <FieldLabel htmlFor={`${id}-keep`}>Keep</FieldLabel>
          <Select
            value={keep}
            onValueChange={(value) => value && setKeep(value)}
          >
            <SelectTrigger id={`${id}-keep`} className="w-full">
              <SelectValue>{(v: string) => keepLabel(v)}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {keepOptions.map((k) => (
                <SelectItem key={k} value={k}>
                  {keepLabel(k)}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <FieldError>{error?.fieldError("keepLast")}</FieldError>
        </Field>
        <div className="flex gap-4">
          <Field
            data-invalid={
              !!error?.fieldError("paddingBeforeMinutes") || undefined
            }
          >
            <FieldLabel htmlFor={`${id}-before`}>Start early (min)</FieldLabel>
            <Input
              id={`${id}-before`}
              type="number"
              min={0}
              max={120}
              placeholder="Default"
              value={before}
              onChange={(e) => setBefore(e.target.value)}
            />
            <FieldError>{error?.fieldError("paddingBeforeMinutes")}</FieldError>
          </Field>
          <Field
            data-invalid={
              !!error?.fieldError("paddingAfterMinutes") || undefined
            }
          >
            <FieldLabel htmlFor={`${id}-after`}>End late (min)</FieldLabel>
            <Input
              id={`${id}-after`}
              type="number"
              min={0}
              max={240}
              placeholder="Default"
              value={after}
              onChange={(e) => setAfter(e.target.value)}
            />
            <FieldError>{error?.fieldError("paddingAfterMinutes")}</FieldError>
          </Field>
        </div>
        <Field orientation="horizontal">
          <Switch
            id={`${id}-repeats`}
            checked={skipRepeats}
            onCheckedChange={setSkipRepeats}
          />
          <FieldLabel htmlFor={`${id}-repeats`} className="font-normal">
            Skip episodes already recorded
          </FieldLabel>
        </Field>
        {error && !error.problem?.errors && (
          <FieldError>{error.message}</FieldError>
        )}
        <div className="flex items-center justify-end gap-2">
          <DialogClose render={<Button type="button" variant="ghost" />}>
            Cancel
          </DialogClose>
          <Button type="submit" disabled={save.isPending}>
            {save.isPending && <Spinner data-icon="inline-start" />}
            Save
          </Button>
        </div>
      </FieldGroup>
    </form>
  )
}
