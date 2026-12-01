import type { LiveChannel } from "@/api/client"

/** The group filter's value for this user's starred channels (no playlist group starts with a colon). */
export const FAVORITES = ":favorites"

/** The channels in a group of the filter (all of them without one), in the order everyone sees. */
export function inGroup(channels: LiveChannel[], group: string | undefined) {
  if (!group) return channels
  if (group === FAVORITES) return channels.filter((c) => c.favorite)
  return channels.filter((c) => c.group === group)
}

/** What the filter shows for a group. */
export function groupLabel(group: string) {
  return group === "all"
    ? "All groups"
    : group === FAVORITES
      ? "Favourites"
      : group
}
