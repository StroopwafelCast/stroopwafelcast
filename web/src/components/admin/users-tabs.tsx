import { useQuery } from "@tanstack/react-query"
import { ProviderSettings } from "@/components/admin/provider-settings"
import { SignInPanel, signInQuery } from "@/components/admin/sign-in-panel"
import { UsersPanel } from "@/components/admin/users-panel"
import { Badge } from "@/components/ui/badge"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"

/** The tabs after the list of users, as in the address (`?part=`). */
export const USERS_PARTS = ["security", "provider", "failed"] as const
export type UsersPart = (typeof USERS_PARTS)[number]

// This row is inside the page's own tabs, a column on wide screens, whose styles reach in here.
const TRIGGER =
  "flex-none group-data-vertical/tabs:w-auto group-data-vertical/tabs:justify-center group-data-vertical/tabs:py-0.5 group-data-vertical/tabs:after:top-auto group-data-vertical/tabs:after:right-0 group-data-vertical/tabs:after:bottom-[-5px] group-data-vertical/tabs:after:left-0 group-data-vertical/tabs:after:w-auto"

/** Administration → Users: the people, the security settings, the provider and what failed, in the row of tabs Live TV has. */
export function UsersTabs({
  part,
  onPart,
}: {
  part: UsersPart | undefined
  onPart: (part: UsersPart | undefined) => void
}) {
  const paused = useQuery(signInQuery()).data?.paused.length ?? 0
  return (
    <Tabs
      className="gap-0"
      value={part ?? "users"}
      onValueChange={(value) =>
        onPart(value === "users" ? undefined : (value as UsersPart))
      }
    >
      <div className="[scrollbar-width:none] overflow-x-auto border-b px-4 [&::-webkit-scrollbar]:hidden">
        <TabsList
          variant="line"
          className="h-10 group-data-vertical/tabs:h-10 group-data-vertical/tabs:flex-row"
        >
          <TabsTrigger value="users" className={TRIGGER}>
            Users
          </TabsTrigger>
          <TabsTrigger value="security" className={TRIGGER}>
            Security
          </TabsTrigger>
          <TabsTrigger value="provider" className={TRIGGER}>
            Authentication provider
          </TabsTrigger>
          <TabsTrigger value="failed" className={TRIGGER}>
            Failed sign-ins
            {paused > 0 && (
              <Badge variant="secondary" className="h-4 px-1">
                {paused} paused
              </Badge>
            )}
          </TabsTrigger>
        </TabsList>
      </div>
      <TabsContent value="users">
        <UsersPanel />
      </TabsContent>
      <TabsContent value="security">
        <SignInPanel view="settings" />
      </TabsContent>
      <TabsContent value="provider" className="p-4">
        <ProviderSettings />
      </TabsContent>
      <TabsContent value="failed">
        <SignInPanel view="failed" />
      </TabsContent>
    </Tabs>
  )
}
