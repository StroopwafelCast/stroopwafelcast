import { useCallback, useState } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { useNavigate } from "@tanstack/react-router"
import { fetchClient } from "@/api/client"
import { clearUserData, setSession } from "@/api/session"
import {
  AccountDialog,
  type AccountTab,
} from "@/components/account/account-dialog"
import { DeviceNotices } from "@/components/auth/device-notices"
import { SignInDeviceDialog } from "@/components/auth/sign-in-device-dialog"
import { SignInNotices } from "@/components/auth/sign-in-notices"
import { Icon } from "@/components/icon"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { UserAvatar } from "@/components/user-avatar"
import {
  InfoIcon,
  LogoutIcon,
  ServerIcon,
  SettingsIcon,
  SignInCodeIcon,
  TvLayoutIcon,
  UserIcon,
} from "@/lib/icons"
import { changeServer, inXboxApp, setTvOn, useTv } from "@/lib/tv/tv-mode"
import { useMe } from "@/lib/use-me"

/**
 * The signed-in person's menu (the top bar, and the TV layout's tabs): their account, signing another device in with its
 * code, TV layout, the server (in the Xbox app), sign out.
 */
export function UserMenu() {
  const me = useMe()
  const tv = useTv()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [account, setAccount] = useState<AccountTab | null>(null)
  const [signingIn, setSigningIn] = useState(false)
  // The device a notice is about; none from the menu, where its code is typed.
  const [deviceCode, setDeviceCode] = useState<string | null>(null)

  // Stable, since the notices follow them.
  const signInDevice = useCallback((code: string) => {
    setDeviceCode(code)
    setSigningIn(true)
  }, [])
  const showDevices = useCallback(() => setAccount("devices"), [])
  const showUsers = useCallback(
    () => void navigate({ to: "/admin", search: { tab: "users" } }),
    [navigate]
  )

  const logout = async () => {
    await fetchClient.POST("/api/auth/logout")
    setSession(queryClient, null)
    await navigate({ to: "/login", search: {} })
    clearUserData(queryClient)
  }

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger
          render={<Button variant="ghost" size="sm" className="gap-1.5" />}
        >
          {me.imageHash ? <UserAvatar user={me} /> : <Icon icon={UserIcon} />}
          <span className="max-w-32 truncate">{me.displayName}</span>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-52 tv:w-auto">
          <DropdownMenuGroup>
            <DropdownMenuLabel className="flex items-center gap-2">
              <UserAvatar user={me} className="size-7" />
              <span className="min-w-0">
                <span className="block truncate">{me.displayName}</span>
                <span className="block truncate text-[0.625rem] font-normal">
                  {me.displayName !== me.username && `${me.username} · `}
                  {me.isAdmin ? "Administrator" : "User"}
                </span>
              </span>
            </DropdownMenuLabel>
          </DropdownMenuGroup>
          <DropdownMenuSeparator />
          {/* The TV layout has no sidebar: Administration is here (with the Xbox cursor, or a computer). */}
          {tv && me.isAdmin && (
            <DropdownMenuItem onClick={() => void navigate({ to: "/admin" })}>
              <Icon icon={SettingsIcon} />
              Administration
            </DropdownMenuItem>
          )}
          <DropdownMenuItem onClick={() => setAccount("profile")}>
            <Icon icon={UserIcon} />
            Account…
          </DropdownMenuItem>
          <DropdownMenuItem onClick={() => setSigningIn(true)}>
            <Icon icon={SignInCodeIcon} />
            Sign in another device…
          </DropdownMenuItem>
          <DropdownMenuCheckboxItem
            checked={tv}
            onCheckedChange={(on) => setTvOn(on)}
          >
            <Icon icon={TvLayoutIcon} />
            TV layout
          </DropdownMenuCheckboxItem>
          {inXboxApp() && (
            <DropdownMenuItem onClick={changeServer}>
              <Icon icon={ServerIcon} />
              Change server…
            </DropdownMenuItem>
          )}
          <DropdownMenuItem onClick={logout}>
            <Icon icon={LogoutIcon} />
            Sign out
          </DropdownMenuItem>
          <DropdownMenuItem onClick={() => void navigate({ to: "/about" })}>
            <Icon icon={InfoIcon} />
            About
          </DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenu>
      <AccountDialog tab={account} onTabChange={setAccount} />
      <SignInDeviceDialog
        open={signingIn}
        onOpenChange={(open) => {
          setSigningIn(open)
          if (!open) setDeviceCode(null)
        }}
        initialCode={deviceCode}
      />
      {!signingIn && <DeviceNotices onSignIn={signInDevice} />}
      {me.isAdmin && (
        <SignInNotices onShowDevices={showDevices} onShowUsers={showUsers} />
      )}
    </>
  )
}
