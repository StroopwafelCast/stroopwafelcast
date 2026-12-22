import { useCallback, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { useNavigate } from "@tanstack/react-router"
import { fetchClient } from "@/api/client"
import { navigationQuery } from "@/api/queries"
import { clearUserData, setSession } from "@/api/session"
import { DeviceNotices } from "@/components/auth/device-notices"
import { SignInDeviceDialog } from "@/components/auth/sign-in-device-dialog"
import { SignInNotices } from "@/components/auth/sign-in-notices"
import { Icon } from "@/components/icon"
import { ChangePasswordDialog } from "@/components/layout/change-password-dialog"
import { DevicesDialog } from "@/components/layout/devices-dialog"
import { MusicAppsDialog } from "@/components/layout/music-apps"
import { ProfileDialog } from "@/components/layout/profile-dialog"
import { TwoFactorDialog } from "@/components/layout/two-factor-dialog"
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
  DevicesIcon,
  InfoIcon,
  LogoutIcon,
  MusicAppsIcon,
  PasswordIcon,
  ServerIcon,
  SettingsIcon,
  SignInCodeIcon,
  TvLayoutIcon,
  TwoFactorIcon,
  UserIcon,
} from "@/lib/icons"
import { changeServer, inXboxApp, setTvOn, useTv } from "@/lib/tv/tv-mode"
import { useMe } from "@/lib/use-me"

/**
 * The signed-in person's menu (the top bar, and the TV layout's tabs): profile, password, two-factor, devices, music apps (while an admin
 * allows them), signing another device in with its code, TV layout, the server (in the Xbox app), sign out.
 */
export function UserMenu() {
  const me = useMe()
  const tv = useTv()
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const [changingPassword, setChangingPassword] = useState(false)
  const [twoFactor, setTwoFactor] = useState(false)
  const [devices, setDevices] = useState(false)
  const [editingProfile, setEditingProfile] = useState(false)
  const [musicApps, setMusicApps] = useState(false)
  const [signingIn, setSigningIn] = useState(false)
  // The device a notice is about; none from the menu, where its code is typed.
  const [deviceCode, setDeviceCode] = useState<string | null>(null)
  const offersMusicApps = !!useQuery(navigationQuery()).data?.musicApps

  // Stable, since the notices follow them.
  const signInDevice = useCallback((code: string) => {
    setDeviceCode(code)
    setSigningIn(true)
  }, [])
  const showDevices = useCallback(() => setDevices(true), [])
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
            <DropdownMenuLabel>
              {me.displayName}
              <span className="block text-[0.625rem] font-normal text-muted-foreground">
                {me.displayName !== me.username && `${me.username} · `}
                {me.isAdmin ? "Administrator" : "User"}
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
          <DropdownMenuItem onClick={() => void navigate({ to: "/about" })}>
            <Icon icon={InfoIcon} />
            About
          </DropdownMenuItem>
          <DropdownMenuItem onClick={() => setEditingProfile(true)}>
            <Icon icon={UserIcon} />
            Profile…
          </DropdownMenuItem>
          <DropdownMenuItem onClick={() => setChangingPassword(true)}>
            <Icon icon={PasswordIcon} />
            Change password…
          </DropdownMenuItem>
          <DropdownMenuItem onClick={() => setTwoFactor(true)}>
            <Icon icon={TwoFactorIcon} />
            Two-factor authentication…
          </DropdownMenuItem>
          <DropdownMenuItem onClick={showDevices}>
            <Icon icon={DevicesIcon} />
            Devices…
          </DropdownMenuItem>
          {offersMusicApps && (
            <DropdownMenuItem onClick={() => setMusicApps(true)}>
              <Icon icon={MusicAppsIcon} />
              Subsonic API…
            </DropdownMenuItem>
          )}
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
        </DropdownMenuContent>
      </DropdownMenu>
      <ProfileDialog open={editingProfile} onOpenChange={setEditingProfile} />
      <ChangePasswordDialog
        open={changingPassword}
        onOpenChange={setChangingPassword}
      />
      <TwoFactorDialog open={twoFactor} onOpenChange={setTwoFactor} />
      <DevicesDialog open={devices} onOpenChange={setDevices} />
      <MusicAppsDialog open={musicApps} onOpenChange={setMusicApps} />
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
