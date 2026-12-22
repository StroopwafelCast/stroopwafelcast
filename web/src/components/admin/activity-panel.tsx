import { useEffect, useState } from "react"
import { Link } from "@tanstack/react-router"
import { $api, type Schemas } from "@/api/client"
import { UserAvatar } from "@/components/user-avatar"
import { Badge } from "@/components/ui/badge"
import { Empty, EmptyHeader, EmptyTitle } from "@/components/ui/empty"
import { Skeleton } from "@/components/ui/skeleton"
import { formatBytes, formatClock } from "@/lib/format"
import { imageSrcSet, imageUrl } from "@/lib/images"

type Session = Schemas["ActivityItem"]

const TICKS = 10_000_000

/** Where a session's title goes: the film or episode, the channel, the album; radio has no page of its own. */
function TitleLink({ s }: { s: Session }) {
  const className = "truncate font-medium hover:underline"
  if (s.kind === "Video" && s.itemId)
    return (
      <Link
        to="/items/$itemId"
        params={{ itemId: s.itemId }}
        className={className}
      >
        {s.title}
      </Link>
    )
  if (s.kind === "Live" && s.channelId)
    return (
      <Link
        to="/live/$channelId"
        params={{ channelId: s.channelId }}
        className={className}
      >
        {s.title}
      </Link>
    )
  if (s.kind === "Music" && s.albumId)
    return (
      <Link
        to="/music/albums/$albumId"
        params={{ albumId: s.albumId }}
        className={className}
      >
        {s.title}
      </Link>
    )
  return <span className="truncate font-medium">{s.title}</span>
}

/** Poster-shaped for films, square for logos and covers. */
function Thumb({ s }: { s: Session }) {
  const poster = s.kind === "Video"
  const box = poster ? "h-12 w-8" : "size-12"
  return s.image ? (
    <img
      src={imageUrl(s.image, poster ? 32 : 48)}
      srcSet={imageSrcSet(s.image, poster ? 32 : 48)}
      alt=""
      className={`${box} shrink-0 rounded-sm bg-muted object-cover`}
    />
  ) : (
    <div className={`${box} shrink-0 rounded-sm bg-muted`} />
  )
}

/** Counts on by itself between the server's answers; `at` is when the last one came. */
function Progress({
  position,
  duration,
  paused,
  at,
}: {
  position: number
  duration: number
  paused: boolean
  at: number
}) {
  const [now, setNow] = useState(at)
  useEffect(() => {
    if (paused) return
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [paused])
  const since = paused ? 0 : Math.max(0, now - at) / 1000
  const current = Math.min(duration, position + since)
  return (
    <div className="flex items-center gap-2">
      <div className="h-1 w-40 max-w-full overflow-hidden rounded-full bg-muted">
        <div
          className="h-full bg-foreground/60"
          style={{ width: `${Math.round((current / duration) * 100)}%` }}
        />
      </div>
      <span
        className="text-[0.6875rem] text-muted-foreground tabular-nums"
        data-testid="activity-position"
      >
        {formatClock(current)} / {formatClock(duration)}
      </span>
    </div>
  )
}

function SessionRow({ s, at }: { s: Session; at: number }) {
  return (
    <li
      className="flex items-center gap-3 px-3 py-2"
      data-testid="activity-session"
    >
      <Thumb s={s} />
      <div className="flex min-w-0 flex-1 flex-col gap-0.5 text-xs">
        <div className="flex min-w-0 items-center gap-2">
          <TitleLink s={s} />
          {s.paused && <Badge variant="secondary">Paused</Badge>}
        </div>
        {s.subtitle && (
          <div className="truncate text-muted-foreground">{s.subtitle}</div>
        )}
        {s.positionTicks != null && !!s.durationTicks && (
          <Progress
            position={s.positionTicks / TICKS}
            duration={s.durationTicks / TICKS}
            paused={s.paused}
            at={at}
          />
        )}
        {s.how && (
          <div className="truncate text-[0.6875rem] text-muted-foreground">
            {s.how}
          </div>
        )}
        <div className="truncate text-[0.6875rem] text-muted-foreground sm:hidden">
          {[s.user.displayName, s.device].filter(Boolean).join(" · ")}
        </div>
      </div>
      <div className="hidden w-56 shrink-0 items-center gap-2 text-xs sm:flex">
        <UserAvatar user={s.user} className="size-6" />
        <div className="min-w-0">
          <div className="truncate">{s.user.displayName}</div>
          <div
            className="truncate text-[0.6875rem] text-muted-foreground"
            title={`Since ${new Date(s.startedAt).toLocaleTimeString()}`}
          >
            {[s.device, s.address].filter(Boolean).join(" · ")}
          </div>
        </div>
      </div>
    </li>
  )
}

/** What's playing now, by whom and how, and what's being recorded. */
export function ActivityPanel() {
  const activity = $api.useQuery("get", "/api/system/activity", undefined, {
    refetchInterval: 5000,
    refetchIntervalInBackground: false,
  })
  const a = activity.data
  if (!a)
    return (
      <div className="p-4">
        <Skeleton className="h-24" />
      </div>
    )

  const playing = a.sessions.filter((s) => !s.paused).length
  return (
    <div className="flex flex-col gap-4 p-4">
      <p
        className="text-xs text-muted-foreground"
        data-testid="activity-summary"
      >
        {[
          `${playing} playing`,
          a.sessions.length > playing &&
            `${a.sessions.length - playing} paused`,
          a.transcoding.available &&
            a.transcoding.max > 0 &&
            `${a.transcoding.running} of ${a.transcoding.max} transcodes`,
          a.recordings.length > 0 && `${a.recordings.length} recording`,
        ]
          .filter(Boolean)
          .join(" · ")}
      </p>
      {a.sessions.length === 0 ? (
        <Empty className="border">
          <EmptyHeader>
            <EmptyTitle>Nothing is playing</EmptyTitle>
          </EmptyHeader>
        </Empty>
      ) : (
        <ul className="divide-y rounded-md border">
          {a.sessions.map((s) => (
            <SessionRow
              key={`${s.user.id}-${s.player}`}
              s={s}
              at={activity.dataUpdatedAt}
            />
          ))}
        </ul>
      )}
      {a.recordings.length > 0 && (
        <section className="rounded-md border">
          <h2 className="flex h-8 items-center border-b px-3 text-xs font-medium">
            Recording now
          </h2>
          <ul className="divide-y text-xs">
            {a.recordings.map((r) => (
              <li key={r.id} className="flex items-center gap-3 px-3 py-1.5">
                <span className="size-2 shrink-0 rounded-full bg-red-600" />
                <span className="min-w-0 flex-1 truncate">
                  <span className="font-medium">{r.title}</span>
                  <span className="text-muted-foreground">
                    {" "}
                    · {r.channelName}
                  </span>
                </span>
                <span className="text-muted-foreground tabular-nums">
                  until{" "}
                  {new Date(r.until).toLocaleTimeString([], {
                    hour: "2-digit",
                    minute: "2-digit",
                  })}{" "}
                  · {formatBytes(r.bytes)}
                </span>
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  )
}
