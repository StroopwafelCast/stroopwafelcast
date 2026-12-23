import { useId, useState } from "react"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import {
  ApiError,
  fetchClient,
  unwrap,
  type RecorderSettings,
} from "@/api/client"
import { recorderSettingsQuery } from "@/api/queries"
import { BrowseButton } from "@/components/admin/folder-picker"
import { Button } from "@/components/ui/button"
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
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import { formatBytes } from "@/lib/format"

type Policy = RecorderSettings["policy"]
type Format = RecorderSettings["format"]

const POLICIES: Record<Policy, string> = {
  RecordingWins: "Disconnect a viewer",
  ViewerWins: "Don't record",
}

const FORMATS: Record<Format, string> = {
  Original: "Original broadcast",
  Converted: "Encoded to H.264 (mp4)",
}

/** Administration → Live TV → Recording: where recordings go, padding, who gets a busy tuner, the space to keep free, the format. */
export function RecorderPanel() {
  const settings = useQuery(recorderSettingsQuery())
  if (settings.isPending)
    return (
      <div className="flex flex-col gap-2 p-4">
        <Skeleton className="h-8 w-96" />
        <Skeleton className="h-8 w-64" />
      </div>
    )
  if (!settings.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        The recorder&apos;s settings couldn&apos;t be loaded.
      </p>
    )
  return (
    <RecorderForm
      key={JSON.stringify(settings.data)}
      settings={settings.data}
    />
  )
}

function RecorderForm({ settings }: { settings: RecorderSettings }) {
  const id = useId()
  const queryClient = useQueryClient()
  const [folder, setFolder] = useState(
    settings.folder ?? settings.defaultFolder
  )
  const [before, setBefore] = useState(String(settings.paddingBeforeMinutes))
  const [after, setAfter] = useState(String(settings.paddingAfterMinutes))
  const [policy, setPolicy] = useState<Policy>(settings.policy)
  const [minFree, setMinFree] = useState(String(settings.minFreeGb))
  const [format, setFormat] = useState<Format>(settings.format)
  const save = useMutation({
    mutationFn: () =>
      unwrap(
        fetchClient.PUT("/api/admin/recorder", {
          body: {
            folder:
              folder.trim() && folder.trim() !== settings.defaultFolder
                ? folder.trim()
                : null,
            paddingBeforeMinutes: Number(before) || 0,
            paddingAfterMinutes: Number(after) || 0,
            policy,
            minFreeGb: Number(minFree) || 0,
            format,
          },
        })
      ),
    onSuccess: (saved) => {
      queryClient.setQueryData(recorderSettingsQuery().queryKey, saved)
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/recordings"],
      })
      toast.success("Recorder settings saved")
    },
  })
  const error = save.error instanceof ApiError ? save.error : null

  return (
    <form
      className="flex max-w-xl flex-col gap-4 p-4"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <FieldGroup className="gap-4">
        <Field data-invalid={!!error?.fieldError("folder") || undefined}>
          <FieldLabel htmlFor={`${id}-folder`}>Recordings folder</FieldLabel>
          <div className="flex items-center gap-1.5">
            <Input
              id={`${id}-folder`}
              value={folder}
              onChange={(e) => setFolder(e.target.value)}
              className="font-mono text-[0.6875rem]"
              aria-invalid={!!error?.fieldError("folder") || undefined}
            />
            <BrowseButton value={folder} allowNewFolder onPick={setFolder} />
          </div>
          {error?.fieldError("folder") ? (
            <FieldError>{error.fieldError("folder")}</FieldError>
          ) : settings.folderProblem ? (
            <FieldError>{settings.folderProblem}</FieldError>
          ) : (
            settings.freeBytes != null && (
              <p className="text-[0.6875rem] text-muted-foreground tabular-nums">
                {formatBytes(settings.freeBytes)} free
              </p>
            )
          )}
        </Field>

        <div className="flex flex-wrap gap-4">
          <Field
            className="w-36"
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
              value={before}
              onChange={(e) => setBefore(e.target.value)}
            />
            <FieldError>{error?.fieldError("paddingBeforeMinutes")}</FieldError>
          </Field>
          <Field
            className="w-36"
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
              value={after}
              onChange={(e) => setAfter(e.target.value)}
            />
            <FieldError>{error?.fieldError("paddingAfterMinutes")}</FieldError>
          </Field>
          <Field
            className="w-36"
            data-invalid={!!error?.fieldError("minFreeGb") || undefined}
          >
            <FieldLabel htmlFor={`${id}-free`}>Keep free (GB)</FieldLabel>
            <Input
              id={`${id}-free`}
              type="number"
              min={0}
              value={minFree}
              onChange={(e) => setMinFree(e.target.value)}
            />
            <FieldError>{error?.fieldError("minFreeGb")}</FieldError>
          </Field>
        </div>

        <Field>
          <FieldLabel htmlFor={`${id}-policy`}>
            When all tuners are busy when a scheduled recording starts…
          </FieldLabel>
          <Select
            value={policy}
            onValueChange={(value) => value && setPolicy(value as Policy)}
          >
            <SelectTrigger id={`${id}-policy`} className="w-56">
              <SelectValue>{(v: Policy) => POLICIES[v]}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {(Object.keys(POLICIES) as Policy[]).map((p) => (
                <SelectItem key={p} value={p}>
                  {POLICIES[p]}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>

        <Field>
          <FieldLabel htmlFor={`${id}-format`}>Recording format</FieldLabel>
          <Select
            value={format}
            onValueChange={(value) => value && setFormat(value as Format)}
          >
            <SelectTrigger id={`${id}-format`} className="w-56">
              <SelectValue>{(v: Format) => FORMATS[v]}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {(Object.keys(FORMATS) as Format[]).map((f) => (
                <SelectItem key={f} value={f}>
                  {FORMATS[f]}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>
      </FieldGroup>

      {error && !error.problem?.errors && (
        <p className="text-xs text-destructive">{error.message}</p>
      )}
      <Button type="submit" className="self-start" disabled={save.isPending}>
        {save.isPending && <Spinner data-icon="inline-start" />}
        Save
      </Button>
    </form>
  )
}
