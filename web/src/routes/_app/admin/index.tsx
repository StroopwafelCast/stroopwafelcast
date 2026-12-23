import { Fragment, useEffect, useRef, type ComponentProps } from "react"
import { createFileRoute, redirect, useNavigate } from "@tanstack/react-router"
import { $api } from "@/api/client"
import { ActivityPanel } from "@/components/admin/activity-panel"
import { BrandingPanel } from "@/components/admin/branding-panel"
import { ImportPanel } from "@/components/admin/import-panel"
import { IssuesPanel } from "@/components/admin/issues-panel"
import { LibrariesPanel } from "@/components/admin/libraries-panel"
import { RadioPanel } from "@/components/admin/radio-panel"
import { PanelTabs } from "@/components/admin/panel-tabs"
import { RecorderPanel } from "@/components/admin/recorder-panel"
import { LiveTvPanel } from "@/components/admin/live-tv-panel"
import { LogsPanel } from "@/components/admin/logs-panel"
import { MetadataPanel } from "@/components/admin/metadata-panel"
import { MusicPanel } from "@/components/admin/music-panel"
import { StatusPanel } from "@/components/admin/status-panel"
import { TasksPanel } from "@/components/admin/tasks-panel"
import { TranscodingPanel } from "@/components/admin/transcoding-panel"
import { UsersTabs } from "@/components/admin/users-tabs"
import { Icon } from "@/components/icon"
import { useSystemTasks } from "@/components/layout/task-indicator"
import { useScans } from "@/components/library/use-scans"
import { useIsMobile } from "@/hooks/use-mobile"
import { Badge } from "@/components/ui/badge"
import { Spinner } from "@/components/ui/spinner"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"
import {
  ActivityIcon,
  AlertIcon,
  BrandingIcon,
  ImportIcon,
  LibraryIcon,
  LiveTvIcon,
  MetadataIcon,
  LogsIcon,
  MusicIcon,
  RadioIcon,
  SystemIcon,
  TasksIcon,
  TranscodingIcon,
  UsersIcon,
} from "@/lib/icons"
import { gpuLabel } from "@/lib/transcoding"

const TABS = [
  "libraries",
  "issues",
  "metadata",
  "music",
  "livetv",
  "radio",
  "users",
  "import",
  "status",
  "transcoding",
  "branding",
  "activity",
  "tasks",
  "logs",
] as const
type Tab = (typeof TABS)[number]

/** The tabs with tabs of their own (`?part=`): those after the first. */
const PARTS: Partial<Record<Tab, string[]>> = {
  livetv: ["recording"],
  users: ["security", "provider", "failed"],
}

/** Tabs that moved into another one, for addresses people kept. */
const MOVED: Record<string, { tab: Tab; part: string }> = {
  recorder: { tab: "livetv", part: "recording" },
  "sign-in": { tab: "users", part: "security" },
}

/** The tabs in the order they're listed, in sections: a label over each in the column, a divider between them in a
 * phone's row. */
const SECTIONS: {
  label: string
  tabs: {
    value: Tab
    label: string
    icon: ComponentProps<typeof Icon>["icon"]
  }[]
}[] = [
  {
    label: "Media",
    tabs: [
      { value: "libraries", label: "Libraries", icon: LibraryIcon },
      { value: "issues", label: "Needs attention", icon: AlertIcon },
      { value: "metadata", label: "Metadata fetching", icon: MetadataIcon },
      { value: "music", label: "Music", icon: MusicIcon },
    ],
  },
  {
    label: "Live TV & radio",
    tabs: [
      { value: "livetv", label: "Live TV", icon: LiveTvIcon },
      { value: "radio", label: "Radio", icon: RadioIcon },
    ],
  },
  {
    label: "People",
    tabs: [
      { value: "users", label: "Users", icon: UsersIcon },
      { value: "import", label: "Import", icon: ImportIcon },
    ],
  },
  {
    label: "System",
    tabs: [
      { value: "status", label: "Status", icon: SystemIcon },
      { value: "transcoding", label: "Transcoding", icon: TranscodingIcon },
      { value: "branding", label: "Branding", icon: BrandingIcon },
      { value: "activity", label: "Activity", icon: ActivityIcon },
      { value: "tasks", label: "Tasks", icon: TasksIcon },
      { value: "logs", label: "Logs", icon: LogsIcon },
    ],
  },
]

/** The page's column: compact tables and forms get hard to read stretched across a 1440p screen. */
const COLUMN = "mx-auto w-full max-w-7xl"

export const Route = createFileRoute("/_app/admin/")({
  validateSearch: (
    search: Record<string, unknown>
  ): { tab?: Tab; level?: "warnings" | "errors"; part?: string } => {
    const { tab, part } = MOVED[search.tab as string] ?? search
    const known = TABS.find((t) => t === tab)
    return {
      tab: known,
      part: known && PARTS[known]?.find((p) => p === part),
      // The Logs tab's level filter (Status links to the warnings).
      level:
        search.level === "warnings" || search.level === "errors"
          ? search.level
          : undefined,
    }
  },
  beforeLoad: ({ context }) => {
    if (!context.me.isAdmin) throw redirect({ to: "/" })
  },
  component: AdminPage,
})

function AdminPage() {
  const { tab = "libraries", level, part } = Route.useSearch()
  const navigate = useNavigate({ from: Route.fullPath })
  const openPart = (next: string | undefined) =>
    void navigate({ search: { tab, part: next }, replace: true })
  const scans = useScans({ idleMs: 20_000 })
  const issues = $api.useQuery("get", "/api/issues", { params: { query: {} } })
  const tasksRunning = useSystemTasks().data?.some((t) => t.state === "Running")
  const ffprobe = scans.data?.ffprobe
  const tmdb = scans.data?.tmdb
  const transcoding = scans.data?.transcoding
  // From md up the tabs are a column on the left of the panels; on a phone that would take a third of the screen, so
  // they're a row under the title there (arrow keys follow: up/down in the column, left/right in the row).
  const phone = useIsMobile()
  // The log scrolls in a box of its own, so the page is as high as the window there; the tabs scroll if they must.
  const ownScroll = tab === "logs"
  // On a phone the tabs are wider than the screen and scroll sideways: the open one is scrolled into view (the row
  // only, never the page), again whenever a tab changes width (the web font coming in, the Needs attention count).
  const tabList = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const list = tabList.current
    if (!list) return
    const reveal = () => {
      const open = list.querySelector("[aria-selected=true]")
      if (!open || list.scrollWidth <= list.clientWidth) return
      const gutter = 16
      const row = list.getBoundingClientRect()
      const tab = open.getBoundingClientRect()
      if (tab.left < row.left + gutter)
        list.scrollLeft -= row.left + gutter - tab.left
      else if (tab.right > row.right - gutter)
        list.scrollLeft += tab.right - (row.right - gutter)
    }
    const observer = new ResizeObserver(reveal)
    for (const trigger of list.children) observer.observe(trigger)
    return () => observer.disconnect()
  }, [tab])

  return (
    <Tabs
      value={tab}
      onValueChange={(value) =>
        void navigate({
          search: { tab: value === "libraries" ? undefined : (value as Tab) },
          replace: true,
        })
      }
      orientation={phone ? "horizontal" : "vertical"}
      className={`flex flex-col gap-0 ${ownScroll ? "h-[calc(100svh-2.5rem-var(--player-bar-h,env(safe-area-inset-bottom)))]" : "md:min-h-[calc(100svh-2.5rem-var(--player-bar-h,env(safe-area-inset-bottom)))]"}`}
    >
      {/* The title and status; the rule spans the page and the row lines up with the column below. */}
      <div className="md:border-b">
        <div
          className={`${COLUMN} flex flex-wrap items-center gap-x-3 px-4 md:h-10 md:flex-nowrap`}
        >
          <h1 className="flex h-10 shrink-0 items-center text-sm font-semibold md:h-auto">
            Administration
          </h1>
          <div className="ml-auto flex min-w-0 flex-wrap items-center justify-end gap-x-3 text-[0.6875rem] text-muted-foreground">
            {tmdb && (
              <span className="flex items-center gap-1">
                {!tmdb.configured ? (
                  <span className="flex items-center gap-1 text-amber-600 dark:text-amber-400">
                    <Icon icon={AlertIcon} className="size-3" />
                    TMDB off: no online metadata for movies and TV shows
                  </span>
                ) : tmdb.keyRejected ? (
                  <span
                    className="flex items-center gap-1 text-destructive"
                    title="TMDB no longer accepts this key. Set your own (free at themoviedb.org) in Metadata fetching."
                    data-testid="tmdb-key-rejected"
                  >
                    <Icon icon={AlertIcon} className="size-3" />
                    TMDB rejected the API key: set another in Metadata fetching
                  </span>
                ) : tmdb.lastError ? (
                  <span
                    className="flex items-center gap-1 text-destructive"
                    title={`${tmdb.lastError}${tmdb.lastErrorAt ? ` (${new Date(tmdb.lastErrorAt).toLocaleString()})` : ""}`}
                  >
                    <Icon icon={AlertIcon} className="size-3" />
                    TMDB unavailable
                  </span>
                ) : (
                  "TMDB"
                )}
              </span>
            )}
            {transcoding?.available && (
              <span
                className="flex items-center gap-1"
                title={`${transcoding.running} of ${transcoding.max} transcodes running`}
                data-testid="transcoding-status"
              >
                {gpuLabel(transcoding.encoder, transcoding.device) ??
                  (transcoding.encoder === "Cpu"
                    ? "Transcoding on the CPU"
                    : "Checking the GPU…")}
              </span>
            )}
            {ffprobe && (
              <span className="flex items-center gap-1">
                {ffprobe.found ? (
                  `ffprobe ${ffprobe.version}`
                ) : (
                  <span className="flex items-center gap-1 text-amber-600 dark:text-amber-400">
                    <Icon icon={AlertIcon} className="size-3" />
                    ffprobe not found: files aren&apos;t probed
                  </span>
                )}
              </span>
            )}
          </div>
        </div>
      </div>
      {/* Phones: the tabs on a row of their own (scrolling sideways if needed) over the panel. From md up: a column on
          the left, stuck under the top bar, whose rule runs down to the bottom of the window or the panel, whichever is
          further (the open tab's line sits on it). */}
      <div
        className={`${COLUMN} flex flex-1 flex-col md:flex-row ${ownScroll ? "min-h-0" : ""}`}
      >
        <div
          className={`border-b md:w-48 md:shrink-0 md:border-r md:border-b-0 md:py-3 md:pl-[7px] ${ownScroll ? "shrink-0 md:overflow-y-auto" : ""}`}
        >
          <TabsList
            ref={tabList}
            variant="line"
            className={`h-10 w-full scroll-px-4 [scrollbar-width:none] justify-start overflow-x-auto px-4 md:h-fit md:overflow-visible md:px-[3px] [&::-webkit-scrollbar]:hidden ${ownScroll ? "" : "md:sticky md:top-13"}`}
          >
            {SECTIONS.map((section, i) => (
              <Fragment key={section.label}>
                {i > 0 && (
                  <div
                    aria-hidden
                    className="mx-1 h-4 w-px shrink-0 bg-border group-data-vertical/tabs:hidden"
                  />
                )}
                <div
                  aria-hidden
                  className="hidden h-6 items-center self-stretch px-1.5 text-[0.6875rem] font-medium text-muted-foreground group-data-vertical/tabs:flex [&:not(:first-child)]:mt-2"
                >
                  {section.label}
                </div>
                {section.tabs.map((t) => (
                  <TabsTrigger key={t.value} value={t.value}>
                    <Icon icon={t.icon} />
                    {t.label}
                    {t.value === "issues" && !!issues.data?.length && (
                      <Badge
                        variant="secondary"
                        className="h-4 px-1 tabular-nums group-data-vertical/tabs:ml-auto"
                      >
                        {issues.data.length}
                      </Badge>
                    )}
                    {t.value === "tasks" && tasksRunning && (
                      <Spinner
                        aria-hidden
                        role="presentation"
                        className="size-3.5 group-data-vertical/tabs:ml-auto"
                      />
                    )}
                  </TabsTrigger>
                ))}
              </Fragment>
            ))}
          </TabsList>
        </div>
        <div
          className={`min-w-0 flex-1 ${ownScroll ? "flex min-h-0 flex-col" : ""}`}
        >
          <TabsContent value="libraries">
            <LibrariesPanel
              scans={scans.data?.scans ?? []}
              waiting={scans.data?.waiting ?? []}
            />
          </TabsContent>
          <TabsContent value="issues">
            <IssuesPanel />
          </TabsContent>
          <TabsContent value="metadata">
            <MetadataPanel />
          </TabsContent>
          <TabsContent value="music">
            <MusicPanel />
          </TabsContent>
          <TabsContent value="livetv">
            <PanelTabs
              part={part}
              onPart={openPart}
              tabs={[
                { label: "Channels", content: <LiveTvPanel /> },
                {
                  part: "recording",
                  label: "Recording",
                  content: <RecorderPanel />,
                },
              ]}
            />
          </TabsContent>
          <TabsContent value="radio">
            <RadioPanel />
          </TabsContent>
          <TabsContent value="users">
            <UsersTabs part={part} onPart={openPart} />
          </TabsContent>
          <TabsContent value="import">
            <ImportPanel />
          </TabsContent>
          <TabsContent value="status">
            <StatusPanel />
          </TabsContent>
          <TabsContent value="transcoding">
            <TranscodingPanel />
          </TabsContent>
          <TabsContent value="branding">
            <BrandingPanel />
          </TabsContent>
          <TabsContent value="activity">
            <ActivityPanel />
          </TabsContent>
          <TabsContent value="tasks">
            <TasksPanel />
          </TabsContent>
          <TabsContent value="logs" className="flex min-h-0 flex-col">
            <LogsPanel
              level={level ?? "all"}
              onLevelChange={(next) =>
                void navigate({
                  search: (s) => ({
                    ...s,
                    level: next === "all" ? undefined : next,
                  }),
                  replace: true,
                })
              }
            />
          </TabsContent>
        </div>
      </div>
    </Tabs>
  )
}
