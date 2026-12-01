import { useState } from "react"
import type { GroupCount } from "@/api/client"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Checkbox } from "@/components/ui/checkbox"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldLabel,
} from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { cn } from "@/lib/utils"

/** Above this many channels the groups are picked before a playlist is added (the server's PlaylistGroups.AskAbove). */
export const ASK_ABOVE = 1000

const count = (n: number) => n.toLocaleString()
const label = (group: string) => group || "No group"

/**
 * Which of a playlist's groups to import. An Xtream account or an m3u_plus link can list ten thousand channels in
 * hundreds of groups: above ASK_ABOVE channels a choice is required, below it all groups come in unless the admin
 * chooses. `value` null is every group. Groups that appeared since the last choice are marked new (they stay out).
 */
export function GroupPicker({
  groups,
  value,
  onChange,
  newGroups = [],
  error,
}: {
  groups: GroupCount[]
  value: string[] | null
  onChange: (value: string[] | null) => void
  newGroups?: string[]
  error?: string
}) {
  const [filter, setFilter] = useState("")
  const total = groups.reduce((n, g) => n + g.channels, 0)
  const required = total > ASK_ABOVE
  if (groups.length === 0) return null

  // All groups, nothing to choose yet.
  if (value === null && !required)
    return (
      <Field>
        <FieldLabel>Groups</FieldLabel>
        <FieldDescription className="flex items-center gap-1">
          All {count(groups.length)} groups ({count(total)} channels).
          <Button
            type="button"
            variant="link"
            size="sm"
            className="h-auto p-0 text-xs"
            onClick={() => onChange(groups.map((g) => g.name))}
          >
            Choose…
          </Button>
        </FieldDescription>
      </Field>
    )

  const chosen = new Set(value ?? [])
  const chosenChannels = groups
    .filter((g) => chosen.has(g.name))
    .reduce((n, g) => n + g.channels, 0)
  const term = filter.trim().toLowerCase()
  const shown = term
    ? groups.filter((g) => label(g.name).toLowerCase().includes(term))
    : groups
  const set = (names: string[], on: boolean) => {
    const next = new Set(chosen)
    for (const n of names) {
      if (on) next.add(n)
      else next.delete(n)
    }
    onChange(groups.map((g) => g.name).filter((n) => next.has(n)))
  }

  return (
    <Field data-invalid={!!error || undefined}>
      <FieldLabel>Groups</FieldLabel>
      <FieldDescription>
        {required && chosen.size === 0
          ? `${count(total)} channels in ${count(groups.length)} groups: pick the ones to import.`
          : `${count(chosen.size)} of ${count(groups.length)} groups · ${count(chosenChannels)} of ${count(total)} channels.`}{" "}
        Groups added later stay out until you pick them.
      </FieldDescription>
      <div className="flex items-center gap-1.5">
        <Input
          value={filter}
          onChange={(e) => setFilter(e.target.value)}
          placeholder="Filter groups"
          aria-label="Filter groups"
          className="h-7 flex-1"
        />
        <Button
          type="button"
          size="sm"
          variant="outline"
          onClick={() =>
            set(
              shown.map((g) => g.name),
              true
            )
          }
        >
          All
        </Button>
        <Button
          type="button"
          size="sm"
          variant="outline"
          onClick={() =>
            set(
              shown.map((g) => g.name),
              false
            )
          }
        >
          None
        </Button>
      </div>
      <ul
        className="max-h-48 overflow-y-auto rounded-md border py-1"
        data-testid="group-picker"
      >
        {shown.map((g) => (
          <li key={g.name}>
            <label
              className={cn(
                "flex cursor-pointer items-center gap-2 px-2 py-1 text-xs hover:bg-muted/60",
                !g.name && "text-muted-foreground italic"
              )}
            >
              <Checkbox
                checked={chosen.has(g.name)}
                onCheckedChange={(on) => set([g.name], on)}
              />
              <span className="min-w-0 flex-1 truncate">{label(g.name)}</span>
              {newGroups.includes(g.name) && (
                <Badge variant="outline" className="h-4 px-1 text-[0.625rem]">
                  New
                </Badge>
              )}
              <span className="text-muted-foreground tabular-nums">
                {count(g.channels)}
              </span>
            </label>
          </li>
        ))}
        {shown.length === 0 && (
          <li className="px-2 py-1 text-xs text-muted-foreground">
            No group matches.
          </li>
        )}
      </ul>
      {!required && (
        <Button
          type="button"
          variant="link"
          size="sm"
          className="h-auto self-start p-0 text-xs"
          onClick={() => onChange(null)}
        >
          Import every group
        </Button>
      )}
      <FieldError>{error}</FieldError>
    </Field>
  )
}

/** "1,234 channels", or "1,234 of 12,431 channels" when only some groups are imported. */
export function channelCount(
  channels: number,
  groups: GroupCount[],
  filtered: boolean
) {
  const total = groups.reduce((n, g) => n + g.channels, 0)
  return filtered && total > channels
    ? `${count(channels)} of ${count(total)} channels`
    : `${count(channels)} ${channels === 1 ? "channel" : "channels"}`
}
