import { Wordmark } from "@/components/layout/logo"

export function AuthLayout({ children }: { children: React.ReactNode }) {
  return (
    <div className="flex min-h-svh flex-col items-center justify-center gap-5 bg-muted/30 p-4">
      <h1>
        <Wordmark className="h-10" />
      </h1>
      <div className="w-full max-w-sm">{children}</div>
    </div>
  )
}
