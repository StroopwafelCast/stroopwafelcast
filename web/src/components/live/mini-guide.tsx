import { useEffect, useRef } from "react"
import type { LiveChannel } from "@/api/client"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import { formatTimeOfDay } from "@/lib/format"
import { CloseIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"
import { ChannelLogo, programmeProgress } from "./channel-logo"

/**
 * Channels with what's on, over the picture (no backdrop: the picture keeps playing). A side panel on wide screens,
 * the bottom half on phones. ↑/↓ move the highlight and Enter tunes (the player handles the keys).
 */
export function MiniGuide({
  channels,
  currentId,
  highlight,
  clock,
  onHighlight,
  onPick,
  onClose,
}: {
  channels: LiveChannel[]
  currentId: string
  highlight: number
  clock: number
  onHighlight: (index: number) => void
  onPick: (id: string) => void
  onClose: () => void
}) {
  const list = useRef<HTMLUListElement>(null)
  useEffect(() => {
    list.current
      ?.querySelector(`[data-index="${highlight}"]`)
      ?.scrollIntoView({ block: "nearest" })
  }, [highlight])

  return (
    <aside
      aria-label="Channels"
      data-testid="mini-guide"
      className="absolute inset-x-0 bottom-36 z-[5] flex h-[45%] flex-col bg-black/85 sm:top-0 sm:right-0 sm:bottom-28 sm:left-auto sm:h-auto sm:w-80"
      onPointerMove={(e) => e.stopPropagation()}
    >
      <div className="flex h-10 shrink-0 items-center justify-between border-b border-white/10 px-3">
        <h2 className="text-xs font-semibold">Channels</h2>
        <Button
          variant="ghost"
          size="icon-sm"
          aria-label="Close guide"
          onClick={onClose}
        >
          <Icon icon={CloseIcon} />
        </Button>
      </div>
      <ul
        ref={list}
        role="listbox"
        aria-label="Channels"
        className="min-h-0 flex-1 overflow-y-auto py-1"
      >
        {channels.map((c, i) => {
          const progress = c.now ? programmeProgress(c.now, clock) : null
          return (
            <li
              key={c.id}
              role="option"
              aria-selected={c.id === currentId}
              data-index={i}
              className={cn(
                "flex cursor-default items-center gap-2 px-3 py-1.5 transition-colors",
                i === highlight ? "bg-white/15" : "hover:bg-white/10",
                c.id === currentId && "text-primary"
              )}
              onPointerEnter={() => onHighlight(i)}
              onClick={() => onPick(c.id)}
            >
              <span className="w-6 shrink-0 text-right text-xs text-white/60 tabular-nums">
                {c.number}
              </span>
              <ChannelLogo channel={c} className="h-7 w-12" />
              <div className="flex min-w-0 flex-1 flex-col gap-0.5">
                <span className="truncate text-xs font-medium">{c.name}</span>
                <span className="truncate text-[0.6875rem] text-white/60">
                  {c.now
                    ? c.now.title
                    : c.hasGuide
                      ? "Nothing in the guide now"
                      : "No guide"}
                </span>
                {progress !== null && (
                  <span className="h-0.5 overflow-hidden rounded-full bg-white/15">
                    <span
                      className="block h-full bg-white/70"
                      style={{ width: `${progress * 100}%` }}
                    />
                  </span>
                )}
              </div>
              {c.next && (
                <span className="shrink-0 text-[0.625rem] text-white/50 tabular-nums">
                  {formatTimeOfDay(c.next.start)}
                </span>
              )}
            </li>
          )
        })}
      </ul>
    </aside>
  )
}
