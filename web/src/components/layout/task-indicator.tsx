import { useState } from "react"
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
import { useMe } from "@/lib/use-me"

type Task = Schemas["SystemTask"]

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

/** A spinner in the top bar while a background job runs (admins); opens what's running and how far it is. */
export function TaskIndicator() {
  const me = useMe()
  const [open, setOpen] = useState(false)
  const tasks = useSystemTasks()
  const running = tasks.data?.filter((t) => t.state === "Running") ?? []
  const queued = tasks.data?.filter((t) => t.state === "Queued") ?? []

  // Stays while open, so the list doesn't vanish when the last job finishes.
  if (!me.isAdmin || (!running.length && !open)) return null
  return (
    <Popover open={open} onOpenChange={setOpen}>
      <PopoverTrigger
        render={
          <Button variant="ghost" size="icon" aria-label="Running tasks" />
        }
      >
        <Spinner
          aria-hidden
          role="presentation"
          className={running.length ? undefined : "animate-none opacity-50"}
        />
      </PopoverTrigger>
      <PopoverContent align="end" className="gap-2">
        {!running.length && !queued.length && (
          <p className="text-muted-foreground">Nothing running</p>
        )}
        {running.map((t) => (
          <RunningTask key={t.key} task={t} />
        ))}
        {queued.map((t) => (
          <p key={t.key} className="flex justify-between gap-2">
            <span className="truncate">{t.name}</span>
            <span className="text-muted-foreground">Queued</span>
          </p>
        ))}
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

function RunningTask({ task }: { task: Task }) {
  return (
    <div className="flex flex-col gap-1" data-testid="running-task">
      <p className="truncate font-medium">{task.name}</p>
      <p className="text-muted-foreground tabular-nums">
        {task.progress ?? "Running"}
      </p>
      {!!task.total && (
        <Progress
          aria-label={task.name}
          value={(100 * (task.done ?? 0)) / task.total}
        />
      )}
    </div>
  )
}
