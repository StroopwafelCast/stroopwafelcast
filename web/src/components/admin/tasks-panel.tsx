import { useState } from "react"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, ApiError, fetchClient, unwrap, type Schemas } from "@/api/client"
import { refreshScans } from "@/components/library/use-scans"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Progress } from "@/components/ui/progress"
import { Skeleton } from "@/components/ui/skeleton"
import { Spinner } from "@/components/ui/spinner"
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table"
import { formatRelative } from "@/lib/format"

type Task = Schemas["SystemTask"]

const RESULT_DOT: Record<NonNullable<Task["lastResult"]>, string> = {
  Ok: "bg-emerald-500",
  Partial: "bg-amber-500",
  Failed: "bg-destructive",
}

/** `now`: when the list was fetched (a render reads no clock). */
function NextRun({ task, now }: { task: Task; now: number }) {
  if (task.next) return <>{task.next}</>
  if (!task.nextRunAt) return null
  return new Date(task.nextRunAt).getTime() <= now ? (
    <>Soon</>
  ) : (
    <span title={new Date(task.nextRunAt).toLocaleString()}>
      {formatRelative(task.nextRunAt)}
    </span>
  )
}

/** A bar with what it's about and a percentage above it. */
function Bar({
  label,
  done,
  total,
}: {
  label: string
  done: number
  total: number
}) {
  const percent = Math.min(100, Math.floor((100 * done) / total))
  return (
    <div className="flex flex-col gap-1">
      <p className="flex justify-between gap-3 text-muted-foreground">
        <span className="w-0 grow truncate" title={label}>
          {label}
        </span>
        <span className="shrink-0 tabular-nums">{percent}%</span>
      </p>
      <Progress aria-label={label} value={percent} />
    </div>
  )
}

/** A job up close: how far the item is that it works on, when that takes a while, above the whole. */
function TaskDetails({
  task,
  open,
  onClose,
}: {
  task: Task
  open: boolean
  onClose: () => void
}) {
  return (
    <Dialog open={open} onOpenChange={(next) => !next && onClose()}>
      <DialogContent data-testid="task-details">
        <DialogHeader>
          <DialogTitle>{task.name}</DialogTitle>
          <DialogDescription>{task.description}</DialogDescription>
        </DialogHeader>
        <div className="flex flex-col gap-3">
          {task.state === "Running" ? (
            <>
              {!!task.item?.total && (
                <Bar
                  label={task.item.name}
                  done={task.item.done}
                  total={task.item.total}
                />
              )}
              {task.total ? (
                <Bar
                  label={task.progress ?? "Total"}
                  done={task.done ?? 0}
                  total={task.total}
                />
              ) : (
                <p className="text-muted-foreground">
                  {task.progress ?? "Running"}
                </p>
              )}
            </>
          ) : (
            <p className="text-muted-foreground">
              {task.state === "Queued"
                ? "Queued"
                : (task.lastSummary ?? "Not running")}
            </p>
          )}
        </div>
      </DialogContent>
    </Dialog>
  )
}

/** The background jobs: what runs now, how each last went, when it runs next, and Run now. */
export function TasksPanel() {
  const queryClient = useQueryClient()
  const tasks = $api.useQuery("get", "/api/system/tasks", undefined, {
    refetchInterval: (q) =>
      q.state.data?.some((t) => t.state === "Running" || t.state === "Queued")
        ? 1000
        : 15_000,
    refetchIntervalInBackground: false,
  })
  // The key stays while the dialog closes, so it doesn't empty first.
  const [details, setDetails] = useState({ key: "", open: false })
  const run = useMutation({
    mutationFn: (key: string) =>
      unwrap(
        fetchClient.POST("/api/system/tasks/{key}/run", {
          params: { path: { key } },
        })
      ),
    onSuccess: (_, key) => {
      if (key.startsWith("scan:")) refreshScans(queryClient)
      void queryClient.invalidateQueries({
        queryKey: ["get", "/api/system/tasks"],
      })
    },
    onError: (error) =>
      toast.error(
        error instanceof ApiError ? error.message : "Couldn't start it"
      ),
  })

  if (!tasks.data)
    return (
      <div className="p-4">
        <Skeleton className="h-40" />
      </div>
    )

  const detailed = tasks.data.find((t) => t.key === details.key)
  const groups = [...new Set(tasks.data.map((t) => t.group))]
  return (
    <div className="flex flex-col gap-4 p-4">
      {groups.map((group) => (
        <div key={group} className="rounded-md border">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{group}</TableHead>
                <TableHead className="w-48">Last run</TableHead>
                <TableHead className="w-40">Next</TableHead>
                <TableHead className="w-20" />
              </TableRow>
            </TableHeader>
            <TableBody>
              {tasks.data
                .filter((t) => t.group === group)
                .map((t) => (
                  <TableRow key={t.key} data-testid={`task-${t.key}`}>
                    <TableCell>
                      <div className="flex items-center gap-2">
                        {t.name}
                        {t.state === "Running" && (
                          <button
                            type="button"
                            aria-label={`${t.name}: details`}
                            className="flex items-center gap-1 text-muted-foreground underline-offset-4 hover:text-foreground hover:underline"
                            onClick={() =>
                              setDetails({ key: t.key, open: true })
                            }
                          >
                            <Spinner className="size-3" />
                            {t.progress ?? "Running"}
                          </button>
                        )}
                        {t.state === "Queued" && (
                          <span className="text-muted-foreground">Queued</span>
                        )}
                      </div>
                    </TableCell>
                    <TableCell className="max-w-72">
                      {t.lastRunAt ? (
                        <div
                          className="flex min-w-0 items-center gap-1.5"
                          title={[
                            new Date(t.lastRunAt).toLocaleString(),
                            t.lastSummary,
                          ]
                            .filter(Boolean)
                            .join("\n")}
                        >
                          {t.lastResult && (
                            <span
                              className={`size-1.5 shrink-0 rounded-full ${RESULT_DOT[t.lastResult]}`}
                            />
                          )}
                          <span className="shrink-0">
                            {formatRelative(t.lastRunAt)}
                          </span>
                          {t.lastSummary && (
                            <span
                              className={`truncate ${t.lastResult === "Failed" ? "text-destructive" : "text-muted-foreground"}`}
                            >
                              · {t.lastSummary}
                            </span>
                          )}
                        </div>
                      ) : (
                        <span className="text-muted-foreground">Never</span>
                      )}
                    </TableCell>
                    <TableCell className="text-muted-foreground">
                      <NextRun task={t} now={tasks.dataUpdatedAt} />
                    </TableCell>
                    <TableCell className="py-0.5 text-right">
                      {t.canRun && (
                        <Button
                          size="xs"
                          variant="outline"
                          disabled={
                            t.state !== "Idle" ||
                            (run.isPending && run.variables === t.key)
                          }
                          onClick={() => run.mutate(t.key)}
                        >
                          Run now
                        </Button>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
            </TableBody>
          </Table>
        </div>
      ))}
      {detailed && (
        <TaskDetails
          task={detailed}
          open={details.open}
          onClose={() => setDetails((d) => ({ ...d, open: false }))}
        />
      )}
    </div>
  )
}
