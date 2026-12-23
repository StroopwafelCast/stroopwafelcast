import { Banner, ServerName } from "@/components/layout/logo"

export function AuthLayout({ children }: { children: React.ReactNode }) {
  return (
    <div className="flex min-h-svh flex-col items-center justify-center gap-5 bg-muted/30 p-4">
      <h1>
        <Banner className="h-16 max-w-80">
          <ServerName className="h-10 max-w-80" text="text-2xl" />
        </Banner>
      </h1>
      <div className="w-full max-w-sm">{children}</div>
    </div>
  )
}
