import {
  useMutation,
  useQueryClient,
  type QueryClient,
} from "@tanstack/react-query"
import { toast } from "sonner"
import { fetchClient, unwrap, type Schemas } from "@/api/client"
import { RECORDING_PATHS } from "@/api/queries"
import { Icon } from "@/components/icon"
import { useNow } from "@/components/live/programme-art"
import { problemMessage } from "@/components/metadata/use-refresh-item"
import { Button } from "@/components/ui/button"
import { Spinner } from "@/components/ui/spinner"
import { RecordIcon, SeriesIcon } from "@/lib/icons"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"

export type ProgrammeRecording = Schemas["ProgrammeRecording"]
export type ProgrammeSeries = Schemas["ProgrammeSeries"]

type Marked = { id: number; recording?: ProgrammeRecording | null }

/** A programme's mark in a cached guide or channel list, set (or cleared) where `match` says. */
function patch(
  data: unknown,
  match: (p: Marked) => boolean,
  recording: ProgrammeRecording | null
): unknown {
  const mark = <T extends Marked | null | undefined>(p: T): T =>
    p && match(p) ? { ...p, recording } : p
  type Channel = { now?: Marked | null; next?: Marked | null }
  const channels = (list: unknown[]) =>
    list.map((c) => {
      if (!c || typeof c !== "object" || !("now" in c)) return c
      const channel = c as Channel
      return { ...channel, now: mark(channel.now), next: mark(channel.next) }
    })
  if (Array.isArray(data)) return channels(data)
  if (data && typeof data === "object" && "programmes" in data) {
    const guide = data as { programmes: Marked[]; channels: unknown[] }
    return {
      ...guide,
      programmes: guide.programmes.map(mark),
      channels: channels(guide.channels),
    }
  }
  return data
}

const MARKED_PATHS = ["/api/livetv/channels", "/api/livetv/guide"]

function mark(
  queryClient: QueryClient,
  match: (p: Marked) => boolean,
  recording: ProgrammeRecording | null
) {
  queryClient.setQueriesData(
    {
      predicate: (q) =>
        q.queryKey[0] === "get" && MARKED_PATHS.includes(String(q.queryKey[1])),
    },
    (data: unknown) => patch(data, match, recording)
  )
}

export function invalidateRecordings(queryClient: QueryClient) {
  for (const path of RECORDING_PATHS)
    void queryClient.invalidateQueries({ queryKey: ["get", path] })
}

/** Records a programme of the guide on a channel: marked in every cached guide and channel list once the server agrees. */
export function useRecordProgramme() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({
      programmeId,
      channelId,
    }: {
      programmeId: number
      channelId: string
    }) =>
      unwrap(
        fetchClient.POST("/api/recordings", {
          body: { programmeId, channelId },
        })
      ),
    onSuccess: (recording, { programmeId }) => {
      mark(queryClient, (p) => p.id === programmeId, {
        id: recording.id,
        status: recording.status,
        ruleId: recording.ruleId ?? null,
        createdByMe: true,
      })
      invalidateRecordings(queryClient)
    },
    onError: (e) => toast.error(problemMessage(e, "Couldn't record it")),
  })
}

/** Cancels a waiting recording, or deletes a recorded one (with its file). */
export function useDeleteRecording() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(
        fetchClient.DELETE("/api/recordings/{id}", { params: { path: { id } } })
      ),
    onSuccess: (_data, id) => {
      mark(queryClient, (p) => p.recording?.id === id, null)
      invalidateRecordings(queryClient)
    },
    onError: (e) => toast.error(problemMessage(e, "Couldn't do that")),
  })
}

/** Stops a recording now, keeping what's recorded. */
export function useStopRecording() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(
        fetchClient.POST("/api/recordings/{id}/stop", {
          params: { path: { id } },
        })
      ),
    onSuccess: (_data, id) => {
      mark(queryClient, (p) => p.recording?.id === id, null)
      invalidateRecordings(queryClient)
    },
    onError: (e) => toast.error(problemMessage(e, "Couldn't stop it")),
  })
}

/** Records a programme's show from now on (each episode once), on its channel; the guide shows what it scheduled. */
export function useRecordSeries() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: ({
      programmeId,
      channelId,
    }: {
      programmeId: number
      channelId: string
    }) =>
      unwrap(
        fetchClient.POST("/api/recordings/rules", {
          body: { programmeId, channelId, anyChannel: false },
        })
      ),
    onSuccess: (rule) => {
      invalidateRecordings(queryClient)
      toast.success(
        rule.scheduled === 1
          ? `Recording ${rule.title}: 1 airing scheduled`
          : `Recording ${rule.title}: ${rule.scheduled} airings scheduled`
      )
    },
    onError: (e) =>
      toast.error(problemMessage(e, "Couldn't record the series")),
  })
}

/** Stops a series: what it scheduled goes, what it recorded stays. */
export function useStopSeries() {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (id: string) =>
      unwrap(
        fetchClient.DELETE("/api/recordings/rules/{id}", {
          params: { path: { id } },
        })
      ),
    onSuccess: () => invalidateRecordings(queryClient),
    onError: (e) => toast.error(problemMessage(e, "Couldn't stop the series")),
  })
}

/**
 * What a programme's series means now: Record series, or Stop series for the one who made it and admins (others see
 * there's one, `mayChange` false).
 */
export function useSeriesAction(programme: RecordTarget, channelId: string) {
  const me = useMe()
  const record = useRecordSeries()
  const stop = useStopSeries()
  const series = programme.series
  const mayChange = !series || series.createdByMe || me.isAdmin
  return {
    label: !series
      ? "Record series"
      : mayChange
        ? "Stop series"
        : "Series recording",
    series,
    mayChange,
    busy: record.isPending || stop.isPending,
    run: () => {
      if (!series) record.mutate({ programmeId: programme.id, channelId })
      else stop.mutate(series.id)
    },
  }
}

/** Record series, or stop it, as a button (the guide's popover). */
export function SeriesButton({
  programme,
  channelId,
}: {
  programme: RecordTarget
  channelId: string
}) {
  const action = useSeriesAction(programme, channelId)
  return (
    <Button
      size="sm"
      variant={action.series ? "secondary" : "outline"}
      disabled={action.busy || !action.mayChange}
      data-testid="series-button"
      onClick={(e) => {
        e.preventDefault()
        e.stopPropagation()
        action.run()
      }}
    >
      {action.busy ? (
        <Spinner data-icon="inline-start" />
      ) : (
        <SeriesGlyph active={!!action.series} data-icon="inline-start" />
      )}
      {action.label}
    </Button>
  )
}

/** The series icon: red while a series records the show. */
export function SeriesGlyph({
  active,
  className,
  ...props
}: {
  active?: boolean
  className?: string
  "data-icon"?: string
  "aria-label"?: string
}) {
  return (
    <Icon
      icon={SeriesIcon}
      className={cn(active && "text-red-500", className)}
      {...props}
    />
  )
}

/** The red dot of a programme that will be recorded (a ring) or is recording now (filled). */
export function RecordDot({
  recording,
  className,
}: {
  recording: ProgrammeRecording
  className?: string
}) {
  return (
    <span
      aria-label={
        recording.status === "Recording" ? "Recording" : "Will be recorded"
      }
      title={
        recording.status === "Recording" ? "Recording" : "Will be recorded"
      }
      className={cn(
        "inline-block size-1.5 shrink-0 rounded-full",
        recording.status === "Recording"
          ? "bg-red-500"
          : "bg-transparent ring-1 ring-red-500 ring-inset",
        className
      )}
    />
  )
}

export type RecordTarget = {
  id: number
  title: string
  end: string
  recording?: ProgrammeRecording | null
  series?: ProgrammeSeries | null
}

/**
 * What recording a programme of the guide means now: Record while it hasn't ended; Cancel recording (Skip this one,
 * when a series scheduled it) / Stop recording for the one who scheduled it and admins (others see it's being
 * recorded, `mayChange` false). Null when there's nothing to do (it ended and wasn't recorded).
 */
export function useRecordAction(programme: RecordTarget, channelId: string) {
  const me = useMe()
  const record = useRecordProgramme()
  const cancel = useDeleteRecording()
  const stop = useStopRecording()
  const now = useNow()
  const recording = programme.recording
  if (new Date(programme.end).getTime() <= now && !recording) return null
  const mayChange = !recording || recording.createdByMe || me.isAdmin
  const label = !recording
    ? "Record"
    : recording.status === "Recording"
      ? mayChange
        ? "Stop recording"
        : "Recording"
      : mayChange
        ? recording.ruleId
          ? "Skip this one"
          : "Cancel recording"
        : "Will be recorded"
  return {
    label,
    recording,
    mayChange,
    busy: record.isPending || cancel.isPending || stop.isPending,
    run: () => {
      if (!recording) record.mutate({ programmeId: programme.id, channelId })
      else if (recording.status === "Recording") stop.mutate(recording.id)
      else cancel.mutate(recording.id)
    },
  }
}

/** The record icon: red, filled while recording. */
export function RecordGlyph({
  recording,
  className,
  ...props
}: {
  recording?: ProgrammeRecording | null
  className?: string
  "data-icon"?: string
}) {
  return (
    <Icon
      icon={RecordIcon}
      className={cn(
        "text-red-500",
        recording?.status === "Recording" && "fill-current",
        className
      )}
      {...props}
    />
  )
}

/** Record, or cancel or stop it, as a button (the guide's popover, the live player's top bar). */
export function RecordButton({
  programme,
  channelId,
  size = "sm",
  iconOnly = false,
  className,
}: {
  programme: RecordTarget
  channelId: string
  size?: "sm" | "icon" | "icon-sm"
  iconOnly?: boolean
  className?: string
}) {
  const action = useRecordAction(programme, channelId)
  if (!action) return null
  const { label, recording } = action
  return (
    <Button
      size={size}
      variant={recording ? "secondary" : "outline"}
      disabled={action.busy || !action.mayChange}
      aria-label={iconOnly ? `${label}: ${programme.title}` : undefined}
      aria-pressed={iconOnly ? !!recording : undefined}
      title={iconOnly ? label : undefined}
      className={className}
      data-testid="record-button"
      onClick={(e) => {
        e.preventDefault()
        e.stopPropagation()
        action.run()
      }}
    >
      {action.busy ? (
        <Spinner data-icon={iconOnly ? undefined : "inline-start"} />
      ) : (
        <RecordGlyph
          recording={recording}
          data-icon={iconOnly ? undefined : "inline-start"}
        />
      )}
      {!iconOnly && label}
    </Button>
  )
}

/** "● REC" over a picture of a channel that's recording now (Home's On now). */
export function RecordingBadge({ className }: { className?: string }) {
  return (
    <span
      title="Recording"
      data-testid="recording-badge"
      className={cn(
        "flex items-center gap-1 rounded-sm bg-black/70 px-1.5 py-0.5 text-[0.625rem] font-semibold tracking-wide text-white",
        className
      )}
    >
      <span className="size-1.5 rounded-full bg-red-500" />
      REC
    </span>
  )
}
