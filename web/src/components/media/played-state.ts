/** Started but not played: a resume point, or some of a show's or season's episodes played. Such an item offers both
 * Mark played and Mark unplayed (which clears the resume point or the episodes). */
export function partlyWatched(item: {
  played: boolean
  positionTicks?: number | null
  playedCount?: number | null
}) {
  return !item.played && (!!item.positionTicks || !!item.playedCount)
}

/** Whether Mark played is offered: not played yet, or played and watched again (a resume point, which marking played
 * clears, so it leaves Continue Watching). */
export function markablePlayed(item: {
  played: boolean
  positionTicks?: number | null
}) {
  return !item.played || !!item.positionTicks
}
