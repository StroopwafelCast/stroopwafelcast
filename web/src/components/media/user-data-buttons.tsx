import { Icon } from "@/components/icon"
import { useUserData } from "@/components/media/use-user-data"
import { Button } from "@/components/ui/button"
import { CheckCircleIcon, CheckIcon, FavouriteIcon } from "@/lib/icons"
import { cn } from "@/lib/utils"

type Target = { id: string; played?: boolean; isFavorite: boolean }

/** "Mark played" / "Played" for a movie, episode, season or whole show (all its episodes). */
export function PlayedButton({
  item,
  compact,
  className,
}: {
  item: Target
  /** Icon only (episode rows). */
  compact?: boolean
  className?: string
}) {
  const userData = useUserData(item.id)
  const label = item.played ? "Played" : "Mark played"
  const toggle = () => userData.mutate({ played: !item.played })
  if (compact)
    return (
      <Button
        size="icon"
        variant="ghost"
        aria-label={item.played ? "Mark unplayed" : "Mark played"}
        aria-pressed={item.played}
        title={item.played ? "Mark unplayed" : "Mark played"}
        onClick={toggle}
        className={cn("text-muted-foreground", className)}
      >
        {/* Played: the same solid check as on posters; unplayed: an outline to click. */}
        {item.played ? (
          <span className="flex size-4.5 items-center justify-center rounded-full bg-primary text-primary-foreground">
            <Icon icon={CheckIcon} className="size-3" strokeWidth={3} />
          </span>
        ) : (
          <Icon icon={CheckCircleIcon} className="size-4.5" />
        )}
      </Button>
    )
  return (
    <Button
      size="lg"
      variant={item.played ? "secondary" : "outline"}
      aria-pressed={item.played}
      title={item.played ? "Mark unplayed" : undefined}
      onClick={toggle}
      className={className}
    >
      <Icon
        icon={CheckCircleIcon}
        data-icon="inline-start"
        className={item.played ? "text-primary" : undefined}
      />
      {label}
    </Button>
  )
}

export function FavoriteButton({
  item,
  className,
}: {
  item: Target
  className?: string
}) {
  const userData = useUserData(item.id)
  return (
    <Button
      size="icon-lg"
      variant="outline"
      aria-label={
        item.isFavorite ? "Remove from favourites" : "Add to favourites"
      }
      aria-pressed={item.isFavorite}
      title={item.isFavorite ? "Remove from favourites" : "Add to favourites"}
      onClick={() => userData.mutate({ isFavorite: !item.isFavorite })}
      className={className}
    >
      <Icon
        icon={FavouriteIcon}
        className={item.isFavorite ? "fill-current text-red-500" : undefined}
      />
    </Button>
  )
}
