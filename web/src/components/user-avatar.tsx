import { Avatar, AvatarFallback, AvatarImage } from "@/components/ui/avatar"
import { cn } from "cn"

type Person = { id: string; displayName: string; imageHash?: string | null }

/** A person's picture (versioned by its hash, so it's cached for good), served to everyone signed in. */
export function userImageUrl(person: Person) {
  return person.imageHash
    ? `/api/users/${person.id}/image?v=${person.imageHash}`
    : null
}

/** Their picture, or their initial on a plain circle. */
export function UserAvatar({
  user,
  className,
}: {
  user: Person
  className?: string
}) {
  const url = userImageUrl(user)
  return (
    <Avatar size="sm" className={cn("size-5", className)}>
      {url && <AvatarImage src={url} alt="" />}
      <AvatarFallback className="text-[0.625rem] font-medium">
        {user.displayName.trim().charAt(0).toUpperCase() || "?"}
      </AvatarFallback>
    </Avatar>
  )
}
