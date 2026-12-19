import { LogoMark } from "@/components/layout/logo"

/**
 * A page of the setup wizard: a window of one size with the title on top and the buttons at the bottom right, so Next
 * stays in one place. On a phone it fills the screen.
 */
export function SetupWindow({
  title,
  footer,
  onSubmit,
  children,
}: {
  title: string
  footer: React.ReactNode
  onSubmit: () => void
  children: React.ReactNode
}) {
  return (
    <div className="flex min-h-svh items-center justify-center bg-muted/30 sm:p-4">
      <form
        onSubmit={(e) => {
          e.preventDefault()
          onSubmit()
        }}
        className="flex h-svh w-full flex-col overflow-hidden bg-card text-card-foreground sm:h-[31.25rem] sm:max-h-[calc(100svh-2rem)] sm:max-w-[46.875rem] sm:rounded-lg sm:ring-1 sm:ring-foreground/10"
      >
        <header className="flex items-center gap-2 border-b px-4 pt-[max(0.625rem,env(safe-area-inset-top))] pb-2.5">
          <LogoMark />
          <h1 className="font-heading text-base font-medium">{title}</h1>
        </header>
        <div className="flex min-h-0 flex-1 flex-col gap-4 overflow-y-auto p-5 text-sm/relaxed sm:p-8">
          {children}
        </div>
        <footer className="flex justify-end gap-2 border-t px-4 pt-2.5 pb-[max(0.625rem,env(safe-area-inset-bottom))]">
          {footer}
        </footer>
      </form>
    </div>
  )
}
