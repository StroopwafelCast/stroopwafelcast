import { useId } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { Field, FieldGroup, FieldLabel } from "@/components/ui/field"
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select"
import { Skeleton } from "@/components/ui/skeleton"
import { gpuLabel, hardwareOptionLabel } from "@/lib/transcoding"

/** The most conversions at once that the server takes (TranscodeHardware.MostTranscodes). */
const MOST = 12

/** Administration → Transcoding: what converts video, where HDR is converted, and how many at once. Saved at once. */
export function TranscodingPanel() {
  const status = $api.useQuery("get", "/api/system/status", undefined, {
    refetchInterval: 10_000,
    refetchIntervalInBackground: false,
  })
  if (status.isPending)
    return (
      <div className="flex flex-col gap-2 p-4">
        <Skeleton className="h-8 w-64" />
        <Skeleton className="h-8 w-64" />
      </div>
    )
  if (!status.data)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        The transcoding settings couldn&apos;t be loaded.
      </p>
    )
  const { transcoding, hardware } = status.data.tools
  if (!transcoding.available)
    return (
      <p className="p-4 text-xs text-muted-foreground">
        ffmpeg wasn&apos;t found, so nothing can be converted.
      </p>
    )
  const using =
    gpuLabel(transcoding.encoder, transcoding.device) ??
    (transcoding.encoder === "Cpu" ? "Processor" : "Checking the GPU…")
  return (
    <FieldGroup className="max-w-xl gap-4 p-4">
      <Choice
        setting="hardware"
        label="Hardware"
        value={hardware.choice}
        body={(hardware) => ({ hardware })}
        items={[
          { value: "auto", label: "Automatic" },
          ...(hardware.options ?? []).map((o) => ({
            value: o.id,
            label: hardwareOptionLabel(o),
          })),
        ]}
      />
      {hardware.hdr && (
        <Choice
          setting="hdr"
          label="HDR conversion"
          value={hardware.hdr.choice}
          body={(hdr) => ({ hdr })}
          items={[
            {
              value: "auto",
              label: `Automatic (${hardware.hdr.autoOnGraphics ? "graphics" : "processor"})`,
            },
            { value: "cpu", label: "Processor (better colours)" },
            { value: "graphics", label: "Graphics (faster)" },
          ]}
        />
      )}
      <Choice
        setting="max"
        label="Conversions at the same time"
        value={String(hardware.max ?? 0)}
        body={(max) => ({ max: Number(max) })}
        items={[
          {
            value: "0",
            label: hardware.autoMax
              ? `Automatic (${hardware.autoMax})`
              : "Automatic",
          },
          ...Array.from({ length: MOST }, (_, i) => ({
            value: String(i + 1),
            label: String(i + 1),
          })),
        ]}
      />
      <p className="text-xs tabular-nums" data-testid="transcoding-now">
        {using}
        {transcoding.max > 0 && (
          <span className="text-muted-foreground">
            {" "}
            · {transcoding.running} of {transcoding.max} running
          </span>
        )}
      </p>
    </FieldGroup>
  )
}

function Choice({
  setting,
  label,
  value,
  items,
  body,
}: {
  setting: "hardware" | "hdr" | "max"
  label: string
  value: string
  items: { value: string; label: string }[]
  body: (value: string) => Schemas["TranscodingChoiceRequest"]
}) {
  const id = useId()
  const queryClient = useQueryClient()
  const save = useMutation({
    mutationFn: (choice: string) =>
      unwrap(
        fetchClient.PUT("/api/system/transcoding", { body: body(choice) })
      ),
    onSettled: () =>
      queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/status"],
      }),
    onError: (error) =>
      toast.error(
        error instanceof ApiError ? error.message : "Couldn't change it"
      ),
  })
  return (
    <Field>
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <Select
        items={items}
        value={save.isPending ? save.variables : value}
        onValueChange={(v) => v && save.mutate(v as string)}
        disabled={save.isPending}
      >
        <SelectTrigger id={id} data-testid={`transcoding-${setting}`}>
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          {items.map((i) => (
            <SelectItem key={i.value} value={i.value}>
              {i.label}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
    </Field>
  )
}
