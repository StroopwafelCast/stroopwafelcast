import { useMemo, useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { Link } from "@tanstack/react-router"
import type { Recording } from "@/api/client"
import { recordingRulesQuery, recordingsQuery } from "@/api/queries"
import { Icon } from "@/components/icon"
import { ChannelLogo } from "@/components/live/channel-logo"
import { ProgrammeArt } from "@/components/live/programme-art"
import { resumeSearch } from "@/components/media/play-buttons"
import {
  SeriesGlyph,
  useDeleteRecording,
  useStopRecording,
} from "@/components/live/recording-actions"
import { SeriesSection } from "@/components/live/series"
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
import { Button, buttonVariants } from "@/components/ui/button"
import {
  Empty,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@/components/ui/empty"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import {
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@/components/ui/tooltip"
import {
  firstSentence,
  formatBytes,
  formatRuntime,
  formatWhen,
} from "@/lib/format"
import {
  CheckIcon,
  CloseIcon,
  DeleteIcon,
  PlayIcon,
  RecordIcon,
  StopIcon,
} from "@/lib/icons"
import { imageUrl, recordingImageUrl } from "@/lib/images"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"

function episodeOf(r: Recording) {
  const code =
    r.season != null || r.episode != null
      ? `${r.season != null ? `S${String(r.season).padStart(2, "0")}` : ""}${r.episode != null ? `E${String(r.episode).padStart(2, "0")}` : ""}`
      : null
  return [code, r.subTitle].filter(Boolean).join(" · ")
}

function useMayChange() {
  const me = useMe()
  return (r: Recording) => r.createdByMe || me.isAdmin
}

/** Live TV → Recordings: what's scheduled (and recording now), the series, then what's recorded, grouped by show. */
export function RecordingsView() {
  const scheduled = useQuery(recordingsQuery("Scheduled"))
  const recorded = useQuery(recordingsQuery("Recorded"))
  const rules = useQuery(recordingRulesQuery())
  if (scheduled.isPending || recorded.isPending || rules.isPending)
    return (
      <div className="flex flex-col gap-1 p-4">
        {Array.from({ length: 6 }, (_, i) => (
          <Skeleton key={i} className="h-9" />
        ))}
      </div>
    )
  const nothing =
    !scheduled.data?.length && !recorded.data?.length && !rules.data?.length
  if (nothing)
    return (
      <Empty className="h-full">
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <Icon icon={RecordIcon} />
          </EmptyMedia>
          <EmptyTitle>No recordings</EmptyTitle>
          <EmptyDescription>
            Record a programme or a series from the guide, or a programme while
            watching it.
          </EmptyDescription>
        </EmptyHeader>
      </Empty>
    )
  return (
    <div className="min-h-0 flex-1 overflow-y-auto" data-testid="recordings">
      {!!scheduled.data?.length && <Scheduled recordings={scheduled.data} />}
      {!!rules.data?.length && <SeriesSection rules={rules.data} />}
      {!!recorded.data?.length && <Recorded recordings={recorded.data} />}
    </div>
  )
}

// ---- Scheduled ---------------------------------------------------------------------------------------------------

function Scheduled({ recordings }: { recordings: Recording[] }) {
  const mayChange = useMayChange()
  const stop = useStopRecording()
  const cancel = useDeleteRecording()
  return (
    <section className="flex flex-col gap-1 px-4 pt-3 pb-2">
      <h2 className="text-xs font-semibold text-muted-foreground">Scheduled</h2>
      <ul className="flex flex-col" data-testid="scheduled-recordings">
        {recordings.map((r) => {
          const recording = r.status === "Recording"
          const cancelLabel = recording
            ? "Stop recording"
            : r.ruleId
              ? "Skip this one"
              : "Cancel recording"
          const busy =
            (stop.isPending && stop.variables === r.id) ||
            (cancel.isPending && cancel.variables === r.id)
          return (
            <li
              key={r.id}
              className="flex min-h-8 items-center gap-2 border-b py-0.5 text-xs last:border-b-0"
            >
              <span className="w-28 shrink-0 text-muted-foreground tabular-nums sm:w-32">
                {formatWhen(r.start)}
              </span>
              <ChannelLogo
                channel={{ name: r.channelName, logo: r.channelLogo }}
                className="h-5 w-8"
              />
              <span className="flex min-w-0 flex-1 items-center gap-1.5">
                {r.ruleId && (
                  <SeriesGlyph
                    className="size-3 shrink-0 text-muted-foreground"
                    aria-label="Series"
                  />
                )}
                <span className="truncate font-medium">{r.title}</span>
                {episodeOf(r) && (
                  <span className="hidden truncate text-muted-foreground sm:inline">
                    {episodeOf(r)}
                  </span>
                )}
              </span>
              {recording && (
                <span className="flex shrink-0 items-center gap-1 text-red-500">
                  <span className="size-1.5 rounded-full bg-red-500" />
                  Recording
                </span>
              )}
              {r.conflict && !recording && (
                <Tooltip>
                  <TooltipTrigger
                    render={
                      <Badge variant="destructive" className="shrink-0" />
                    }
                  >
                    Conflict
                  </TooltipTrigger>
                  <TooltipContent>
                    Overlaps with other recordings that need the same tuner or
                    playlist
                  </TooltipContent>
                </Tooltip>
              )}
              {r.problem && !r.conflict && <ProblemBadge problem={r.problem} />}
              {r.createdBy && !r.createdByMe && (
                <span className="hidden shrink-0 text-muted-foreground md:inline">
                  {r.createdBy}
                </span>
              )}
              {mayChange(r) ? (
                <Button
                  size="icon-sm"
                  variant="ghost"
                  disabled={busy}
                  title={cancelLabel}
                  aria-label={`${cancelLabel} ${r.title}`}
                  onClick={() =>
                    recording ? stop.mutate(r.id) : cancel.mutate(r.id)
                  }
                >
                  {busy ? (
                    <Spinner />
                  ) : (
                    <Icon icon={recording ? StopIcon : CloseIcon} />
                  )}
                </Button>
              ) : (
                <span className="size-7 shrink-0" />
              )}
            </li>
          )
        })}
      </ul>
    </section>
  )
}

function ProblemBadge({
  problem,
  failed,
}: {
  problem: string
  failed?: boolean
}) {
  return (
    <Tooltip>
      <TooltipTrigger
        render={
          <Badge
            variant={failed ? "destructive" : "outline"}
            className="max-w-48 shrink-0"
          />
        }
      >
        <span className="min-w-0 truncate">{firstSentence(problem)}</span>
      </TooltipTrigger>
      <TooltipContent className="block">{problem}</TooltipContent>
    </Tooltip>
  )
}

// ---- Recorded ----------------------------------------------------------------------------------------------------

function Recorded({ recordings }: { recordings: Recording[] }) {
  // By show, the show with the newest recording first (the list comes newest first).
  const shows = useMemo(() => {
    const groups = new Map<string, Recording[]>()
    for (const r of recordings) {
      const key = r.title.toLocaleLowerCase()
      groups.set(key, [...(groups.get(key) ?? []), r])
    }
    return [...groups.values()]
  }, [recordings])
  const [deleting, setDeleting] = useState<Recording | null>(null)
  const remove = useDeleteRecording()
  return (
    <section className="flex flex-col gap-3 px-4 pt-3 pb-4">
      <h2 className="text-xs font-semibold text-muted-foreground">Recorded</h2>
      {shows.map((show) => (
        <div key={show[0].id} className="flex flex-col gap-1">
          {show.length > 1 && (
            <h3 className="text-sm font-semibold">
              {show[0].title}
              <span className="ml-1.5 text-xs font-normal text-muted-foreground">
                {show.length}
              </span>
            </h3>
          )}
          <ul className="flex flex-col gap-1">
            {show.map((r) => (
              <RecordedRow
                key={r.id}
                recording={r}
                inShow={show.length > 1}
                onDelete={() => setDeleting(r)}
              />
            ))}
          </ul>
        </div>
      ))}

      <AlertDialog
        open={!!deleting}
        onOpenChange={(open) => !open && setDeleting(null)}
      >
        <AlertDialogContent size="sm">
          <AlertDialogHeader>
            <AlertDialogTitle>Delete {deleting?.title}?</AlertDialogTitle>
            <AlertDialogDescription>
              The recording and its file are deleted for everyone.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              variant="destructive"
              disabled={remove.isPending}
              onClick={() =>
                deleting &&
                remove.mutate(deleting.id, {
                  onSuccess: () => setDeleting(null),
                })
              }
            >
              {remove.isPending && <Spinner data-icon="inline-start" />}
              Delete
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  )
}

function RecordedRow({
  recording: r,
  inShow,
  onDelete,
}: {
  recording: Recording
  inShow: boolean
  onDelete: () => void
}) {
  const mayChange = useMayChange()
  const failed = r.status === "Failed"
  const episode = episodeOf(r)
  const art = (
    <ProgrammeArt
      programme={{
        id: r.id,
        hasImage: !!r.image || r.hasProgrammeImage,
        image: (w) =>
          r.image ? imageUrl(r.image, w) : recordingImageUrl(r.id, w),
      }}
      channel={{ name: r.channelName, logo: r.channelLogo }}
      width={112}
      progress={r.progress ?? undefined}
      className="w-28 shrink-0 rounded-sm"
    />
  )
  const text = (
    <div className="flex min-w-0 flex-1 flex-col gap-0.5">
      <span className="flex min-w-0 items-center gap-1.5 text-sm">
        <span
          className={cn(
            "truncate font-medium",
            r.played && "text-muted-foreground"
          )}
        >
          {inShow ? episode || formatWhen(r.start) : r.title}
        </span>
        {r.played && (
          <Icon
            icon={CheckIcon}
            className="size-3.5 shrink-0 text-muted-foreground"
            aria-label="Played"
          />
        )}
      </span>
      <span className="truncate text-xs text-muted-foreground tabular-nums">
        {[
          !inShow && episode,
          formatWhen(r.start),
          r.channelName,
          formatRuntime(r.runtimeTicks),
          r.format === "Original" && "Original broadcast",
          r.bytes > 0 && formatBytes(r.bytes),
        ]
          .filter(Boolean)
          .join(" · ")}
      </span>
      {r.problem && (
        <span className="flex">
          <ProblemBadge problem={r.problem} failed={failed} />
        </span>
      )}
    </div>
  )
  return (
    <li className="group flex items-center gap-3 rounded-md p-1 transition-colors hover:bg-muted/60">
      {r.itemId ? (
        <Link
          to="/items/$itemId"
          params={{ itemId: r.itemId }}
          className="flex min-w-0 flex-1 items-center gap-3"
        >
          {art}
          {text}
        </Link>
      ) : (
        <div className="flex min-w-0 flex-1 items-center gap-3">
          {art}
          {text}
        </div>
      )}
      {r.itemId && (
        // A link, not a Button rendered as one: Base UI gives that role="button".
        <Link
          to="/play/$itemId"
          params={{ itemId: r.itemId }}
          search={resumeSearch(r.positionTicks)}
          title="Play"
          aria-label={`Play ${r.title}`}
          className={buttonVariants({ variant: "ghost", size: "icon-sm" })}
        >
          <Icon icon={PlayIcon} />
        </Link>
      )}
      {mayChange(r) && (
        <Button
          size="icon-sm"
          variant="ghost"
          title="Delete"
          aria-label={`Delete ${r.title}`}
          onClick={onDelete}
        >
          <Icon icon={DeleteIcon} />
        </Button>
      )}
    </li>
  )
}
