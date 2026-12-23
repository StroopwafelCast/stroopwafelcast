import { useQuery } from "@tanstack/react-query"
import { PanelTabs } from "@/components/admin/panel-tabs"
import { ProviderSettings } from "@/components/admin/provider-settings"
import { SignInPanel, signInQuery } from "@/components/admin/sign-in-panel"
import { UsersPanel } from "@/components/admin/users-panel"
import { Badge } from "@/components/ui/badge"

/** Administration → Users: the people, the security settings, the provider and what failed. */
export function UsersTabs({
  part,
  onPart,
}: {
  part: string | undefined
  onPart: (part: string | undefined) => void
}) {
  const paused = useQuery(signInQuery()).data?.paused.length ?? 0
  return (
    <PanelTabs
      part={part}
      onPart={onPart}
      tabs={[
        { label: "Users", content: <UsersPanel /> },
        {
          part: "security",
          label: "Security",
          content: <SignInPanel view="settings" />,
        },
        {
          part: "provider",
          label: "Authentication provider",
          content: (
            <div className="p-4">
              <ProviderSettings />
            </div>
          ),
        },
        {
          part: "failed",
          label: (
            <>
              Failed sign-ins
              {paused > 0 && (
                <Badge variant="secondary" className="h-4 px-1">
                  {paused} paused
                </Badge>
              )}
            </>
          ),
          content: <SignInPanel view="failed" />,
        },
      ]}
    />
  )
}
