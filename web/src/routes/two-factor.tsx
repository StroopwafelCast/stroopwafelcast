import { useEffect, useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { createFileRoute, redirect, useNavigate } from "@tanstack/react-router"
import { fetchClient } from "@/api/client"
import { clearUserData, meQuery, setSession } from "@/api/session"
import { TwoFactorSetup } from "@/components/auth/two-factor"
import { AuthLayout } from "@/components/layout/auth-layout"
import { Button } from "@/components/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card"

/** Where someone who must have two-factor authentication sets it up before anything else (docs/two-factor.md). */
export const Route = createFileRoute("/two-factor")({
  validateSearch: (search: Record<string, unknown>): { redirect?: string } => ({
    redirect:
      typeof search.redirect === "string" &&
      search.redirect.startsWith("/") &&
      !search.redirect.startsWith("//")
        ? search.redirect
        : undefined,
  }),
  beforeLoad: async ({ context, search }) => {
    const me = await context.queryClient.ensureQueryData(meQuery)
    if (!me) throw redirect({ to: "/login" })
    if (!me.twoFactorSetup) throw redirect({ href: search.redirect ?? "/" })
  },
  component: TwoFactorPage,
})

function TwoFactorPage() {
  const { redirect: redirectTo } = Route.useSearch()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  // Turned on here: the recovery codes stay on screen until Done.
  const [turnedOn, setTurnedOn] = useState(false)
  // A TV waits here while its owner sets it up on a phone.
  const me = useQuery({ ...meQuery, refetchInterval: turnedOn ? false : 5000 })
  const setUpElsewhere = !turnedOn && me.data?.twoFactorSetup === false

  const goOn = async () => {
    await queryClient.refetchQueries({ queryKey: meQuery.queryKey })
    clearUserData(queryClient) // what was refused meanwhile
    await navigate({ href: redirectTo ?? "/" })
  }
  useEffect(() => {
    if (!setUpElsewhere) return
    clearUserData(queryClient)
    void navigate({ href: redirectTo ?? "/" })
  }, [setUpElsewhere, queryClient, navigate, redirectTo])

  const logout = async () => {
    await fetchClient.POST("/api/auth/logout")
    setSession(queryClient, null)
    await navigate({ to: "/login", search: {} })
    clearUserData(queryClient)
  }

  return (
    <AuthLayout>
      <Card>
        <CardHeader>
          <CardTitle>Two-factor authentication</CardTitle>
          <CardDescription>
            This server requires it. Set it up to continue.
          </CardDescription>
        </CardHeader>
        <CardContent className="flex flex-col gap-3">
          <TwoFactorSetup
            onTurnedOn={() => setTurnedOn(true)}
            onDone={() => void goOn()}
          />
          {!turnedOn && (
            <Button variant="ghost" className="w-full" onClick={logout}>
              Sign out
            </Button>
          )}
        </CardContent>
      </Card>
    </AuthLayout>
  )
}
