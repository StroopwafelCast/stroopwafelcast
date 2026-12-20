import { useEffect, useState } from "react"
import { HugeiconsIcon } from "@hugeicons/react"
import { Link } from "@tanstack/react-router"
import { $api, type Schemas } from "@/api/client"
import { Button } from "@/components/ui/button"
import {
  Popover,
  PopoverContent,
  PopoverTrigger,
} from "@/components/ui/popover"
import { Progress } from "@/components/ui/progress"
import { Spinner } from "@/components/ui/spinner"
import { formatRelative } from "@/lib/format"
import { FailedIcon } from "@/lib/icons"
import { firstScans } from "@/lib/setup-progress"
import { useMe } from "@/lib/use-me"
import { cn } from "@/lib/utils"

type Task = Schemas["SystemTask"]

/** Jobs nobody has to wait for: the library is complete without them. They can take hours. */
const FINISHING = new Set(["disc-menus", "trickplay", "segments", "loudness"])

/** A job that failed and runs again by itself. */
const retries = (t: Task) =>
  t.state === "Idle" && t.lastResult === "Failed" && !!t.nextRunAt

/** The background jobs (admins), every second while one runs, else every 5 s: the top bar's spinner and the Tasks tab's. */
export function useSystemTasks() {
  const me = useMe()
  return $api.useQuery("get", "/api/system/tasks", undefined, {
    enabled: me.isAdmin,
    refetchInterval: (q) =>
      q.state.data?.some((t) => t.state === "Running") ? 1000 : 5000,
    refetchIntervalInBackground: false,
  })
}

/** A spinner in the top bar while a background job runs, an exclamation mark after one failed (admins); opens what's running and how far it is. */
export function TaskIndicator() {
  const me = useMe()
  const [open, setOpen] = useState(firstScans.started)
  useEffect(() => {
    firstScans.started = false
  }, [])
  const tasks = useSystemTasks()
  const running = tasks.data?.filter((t) => t.state === "Running") ?? []
  const queued = tasks.data?.filter((t) => t.state === "Queued") ?? []
  const failed = tasks.data?.filter(retries) ?? []
  const shown = [...running, ...queued, ...failed]
  const main = shown.filter((t) => !FINISHING.has(t.key))
  const finishing = shown.filter((t) => FINISHING.has(t.key))

  // Stays while open, so the list doesn't vanish when the last job finishes.
  if (!me.isAdmin || !tasks.data) return null
  if (!running.length && !failed.length && !open) return null
  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger
        render={
          <Button
            variant="ghost"
            size="icon"
            aria-label={failed.length ? "Tasks, some failed" : "Running tasks"}
            className={cn(
              !!running.length && !!failed.length && "w-auto gap-1.5 px-1.5"
            )}
          />
        }
      >
        {(!!running.length || !failed.length) && (
          <Spinner
            aria-hidden
            role="presentation"
            className={running.length ? undefined : "animate-none opacity-50"}
          />
        )}
        {!!failed.length && (
          <HugeiconsIcon
            icon={FailedIcon}
            className="text-destructive"
            data-testid="tasks-failed"
          />
        )}
      </PopoverTrigger>
      <PopoverContent
        align="end"
        // Opened by itself, after the wizard: no focus ring on its link.
        initialFocus={(how) => how !== ""}
        className="max-h-[min(36rem,calc(100svh-4rem))] w-[min(26rem,calc(100vw-1rem))] gap-3 overflow-y-auto p-3.5"
      >
        {!shown.length && (
          <p className="text-muted-foreground">Nothing running</p>
        )}
        {main.map((t) => (
          <TaskRow key={t.key} task={t} now={tasks.dataUpdatedAt} />
        ))}
        {finishing.length > 0 && (
          <section
            aria-labelledby="finishing-touches"
            className="flex flex-col gap-2.5 not-first:border-t not-first:pt-3"
          >
            <h2 id="finishing-touches" className="text-muted-foreground">
              Finishing touches
            </h2>
            {finishing.map((t) => (
              <TaskRow key={t.key} task={t} now={tasks.dataUpdatedAt} quiet />
            ))}
          </section>
        )}
        <Link
          to="/admin"
          search={{ tab: "tasks" }}
          onClick={() => setOpen(false)}
          className="text-muted-foreground hover:text-foreground hover:underline"
        >
          All tasks
        </Link>
      </PopoverContent>
    </Popover>
  )
}

/**
 * A job: its name and how far it is, and a bar when its end is known. A failed one: why, and when it runs again.
 * `quiet`: smaller and dimmer, and with what it's for, because its name alone doesn't say that.
 */
function TaskRow({
  task,
  now,
  quiet,
}: {
  task: Task
  now: number
  quiet?: boolean
}) {
  const running = task.state === "Running"
  const failed = retries(task)
  return (
    <div
      className="flex flex-col gap-1"
      data-testid={
        running ? "running-task" : failed ? "failed-task" : "queued-task"
      }
    >
      <p className="flex items-baseline justify-between gap-3">
        <span className={cn("truncate", !quiet && "text-sm font-medium")}>
          {task.name}
        </span>
        <span
          className={cn(
            "shrink-0 tabular-nums",
            failed ? "text-destructive" : "text-muted-foreground"
          )}
        >
          {running
            ? (task.progress ?? "Running")
            : failed
              ? "Failed"
              : "Queued"}
        </span>
      </p>
      {(failed || quiet) && (
        <p
          className={cn(
            "text-muted-foreground",
            quiet && "text-[0.6875rem] opacity-80"
          )}
        >
          {failed ? (
            <>
              {task.lastSummary && (
                <span className="block text-destructive">
                  {task.lastSummary}
                </span>
              )}
              Tries again{" "}
              {new Date(task.nextRunAt!).getTime() <= now
                ? "soon"
                : formatRelative(task.nextRunAt)}
            </>
          ) : (
            task.description
          )}
        </p>
      )}
      {running && !!task.total && (
        <Progress
          aria-label={task.name}
          className={cn("mt-1", quiet && "opacity-50")}
          value={(100 * (task.done ?? 0)) / task.total}
        />
      )}
    </div>
  )
}
