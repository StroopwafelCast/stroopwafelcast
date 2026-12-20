import { createFileRoute, useNavigate } from "@tanstack/react-router"
import { SignInDeviceDialog } from "@/components/auth/sign-in-device-dialog"
import { normalizeCode } from "@/lib/sign-in-code"

/** The address in a device's QR (`/link?code=…`): the dialog of the user menu's Sign in another device…, then Home. */
export const Route = createFileRoute("/_app/link")({
  validateSearch: (search: Record<string, unknown>): { code?: string } => ({
    code: typeof search.code === "string" ? search.code : undefined,
  }),
  component: LinkPage,
})

function LinkPage() {
  const search = Route.useSearch()
  const navigate = useNavigate()
  return (
    <SignInDeviceDialog
      key={search.code}
      open
      onOpenChange={(open) => {
        if (!open) void navigate({ to: "/", replace: true })
      }}
      initialCode={normalizeCode(search.code ?? "")}
    />
  )
}
