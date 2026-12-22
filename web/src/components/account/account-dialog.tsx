import { useState, type ReactNode } from "react"
import { useQuery } from "@tanstack/react-query"
import { navigationQuery } from "@/api/queries"
import { Devices } from "@/components/account/devices"
import { ListenBrainz } from "@/components/account/listenbrainz"
import { MusicApps } from "@/components/account/music-apps"
import { ChangePassword } from "@/components/account/password"
import { Profile } from "@/components/account/profile"
import { TwoFactorSettings } from "@/components/account/two-factor-settings"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"

export type AccountTab =
  | "profile"
  | "password"
  | "two-factor"
  | "devices"
  | "subsonic"
  | "listenbrainz"

/**
 * The user menu's Account…: one's own name and picture, password, two-factor, devices, what a music app needs and
 * ListenBrainz (while an admin allows them). One size for every tab, so nothing moves.
 */
export function AccountDialog({
  tab,
  onTabChange,
}: {
  /** Null while closed. */
  tab: AccountTab | null
  onTabChange: (tab: AccountTab | null) => void
}) {
  const offers = useQuery(navigationQuery()).data
  return (
    <Dialog
      open={tab !== null}
      onOpenChange={(open) => !open && onTabChange(null)}
    >
      <DialogContent className="h-[min(28rem,calc(100dvh-2rem))] grid-rows-[auto_minmax(0,1fr)] sm:max-w-xl">
        <DialogHeader>
          <DialogTitle>Account</DialogTitle>
        </DialogHeader>
        {tab && (
          <Tabs
            value={tab}
            onValueChange={(value) => onTabChange(value as AccountTab)}
            className="min-h-0 min-w-0 gap-3"
          >
            {/* On a small phone they scroll. */}
            <TabsList className="w-full shrink-0 [scrollbar-width:none] justify-start overflow-x-auto *:px-1 sm:*:px-1.5 [&::-webkit-scrollbar]:hidden">
              <TabsTrigger value="profile">Profile</TabsTrigger>
              <TabsTrigger value="password">Password</TabsTrigger>
              <TabsTrigger value="two-factor">Two-factor</TabsTrigger>
              <TabsTrigger value="devices">Devices</TabsTrigger>
              {offers?.musicApps && (
                <TabsTrigger value="subsonic">Subsonic API</TabsTrigger>
              )}
              {offers?.listenBrainz && (
                <TabsTrigger value="listenbrainz">ListenBrainz</TabsTrigger>
              )}
            </TabsList>
            <Panel value="profile">
              <Profile />
            </Panel>
            <Panel value="password">
              <Again>{(again) => <ChangePassword onDone={again} />}</Again>
            </Panel>
            <Panel value="two-factor">
              <Again>{(again) => <TwoFactorSettings onDone={again} />}</Again>
            </Panel>
            <Panel value="devices">
              <Devices />
            </Panel>
            <Panel value="subsonic">
              <MusicApps />
            </Panel>
            <Panel value="listenbrainz">
              <ListenBrainz />
            </Panel>
          </Tabs>
        )}
      </DialogContent>
    </Dialog>
  )
}

/** Room for the fields' focus rings, which scrolling would cut off. */
function Panel({
  value,
  children,
}: {
  value: AccountTab
  children: ReactNode
}) {
  return (
    <TabsContent value={value} className="-mx-1 min-h-0 overflow-y-auto p-1">
      {children}
    </TabsContent>
  )
}

/** Starts its child over when it's done: a saved form is empty again, and the dialog stays open. */
function Again({ children }: { children: (again: () => void) => ReactNode }) {
  const [round, setRound] = useState(0)
  return <div key={round}>{children(() => setRound((r) => r + 1))}</div>
}
