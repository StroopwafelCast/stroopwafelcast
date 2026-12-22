import { useState } from "react"
import { useQuery, useQueryClient } from "@tanstack/react-query"
import { toast } from "sonner"
import { $api, fetchClient, unwrap } from "@/api/client"
import {
  PasswordStep,
  RecoveryCodes,
  TwoFactorSetup,
} from "@/components/auth/two-factor"
import { Button } from "@/components/ui/button"
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog"
import { Skeleton } from "@/components/ui/skeleton"

/** The user menu's Two-factor authentication… (docs/two-factor.md): anyone's own. */
export function TwoFactorDialog({
  open,
  onOpenChange,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-sm">
        <DialogHeader>
          <DialogTitle>Two-factor authentication</DialogTitle>
        </DialogHeader>
        {open && <TwoFactorSettings onClose={() => onOpenChange(false)} />}
      </DialogContent>
    </Dialog>
  )
}

function TwoFactorSettings({ onClose }: { onClose: () => void }) {
  const queryClient = useQueryClient()
  const options = $api.queryOptions("get", "/api/auth/me/two-factor")
  const status = useQuery({ ...options, staleTime: 0 })
  const [step, setStep] = useState<"setup" | "codes" | "off" | null>(null)
  const [codes, setCodes] = useState<string[] | null>(null)
  const refresh = () => queryClient.invalidateQueries(options)
  const back = () => setStep(null)

  if (codes) return <RecoveryCodes codes={codes} onDone={onClose} />
  // First, so that turning it on (which refreshes the status) keeps the recovery codes on screen.
  if (step === "setup")
    return (
      <TwoFactorSetup
        onTurnedOn={() => void refresh()}
        onDone={onClose}
        onCancel={back}
      />
    )
  if (step === "codes")
    return (
      <PasswordStep
        action="New recovery codes"
        onCancel={back}
        onSubmit={async (password) => {
          const made = await unwrap(
            fetchClient.POST("/api/auth/me/two-factor/recovery-codes", {
              body: { password },
            })
          )
          setCodes(made.codes)
          void refresh()
        }}
      />
    )
  if (step === "off")
    return (
      <PasswordStep
        action="Turn off"
        destructive
        onCancel={back}
        onSubmit={async (password) => {
          await unwrap(
            fetchClient.POST("/api/auth/me/two-factor/off", {
              body: { password },
            })
          )
          void refresh()
          toast.success("Two-factor authentication is off")
          onClose()
        }}
      />
    )
  if (status.isPending) return <Skeleton className="h-16 w-full" />
  if (!status.data)
    return (
      <p className="text-xs text-muted-foreground">
        The settings couldn&apos;t be loaded.
      </p>
    )
  if (!status.data.enabled)
    return (
      <div className="flex flex-col gap-3">
        <p className="text-xs text-muted-foreground">
          Signing in with your password also asks for a code from an app on your
          phone.
        </p>
        <Button className="self-end" onClick={() => setStep("setup")}>
          Set up
        </Button>
      </div>
    )
  return (
    <div className="flex flex-col gap-3">
      <p className="text-xs">
        On · {status.data.recoveryCodesLeft} recovery{" "}
        {status.data.recoveryCodesLeft === 1 ? "code" : "codes"} left
      </p>
      <div className="flex flex-wrap gap-2">
        <Button variant="outline" onClick={() => setStep("codes")}>
          New recovery codes
        </Button>
        <Button variant="outline" onClick={() => setStep("setup")}>
          Use another phone
        </Button>
        {!status.data.required && (
          <Button variant="ghost" onClick={() => setStep("off")}>
            Turn off
          </Button>
        )}
      </div>
    </div>
  )
}
