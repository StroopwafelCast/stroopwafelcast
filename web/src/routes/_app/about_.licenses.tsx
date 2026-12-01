import { useState } from "react"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute } from "@tanstack/react-router"
import { $api } from "@/api/client"
import type { components } from "@/api/schema"
import { Icon } from "@/components/icon"
import { Spinner } from "@/components/ui/spinner"
import { ChevronRightIcon } from "@/lib/icons"
import { useTv } from "@/lib/tv/tv-mode"
import { cn } from "@/lib/utils"

type ThirdPartyList = components["schemas"]["ThirdPartyList"]
type ThirdPartyPackage = components["schemas"]["ThirdPartyPackage"]

export const Route = createFileRoute("/_app/about_/licenses")({
  component: LicensesPage,
})

/** The web app's list, written by the build (vite-licenses.ts; served by Vite itself in dev). */
async function webList(): Promise<ThirdPartyList> {
  const response = await fetch("/third-party/web.json")
  if (!response.ok)
    throw new Error(`The web app's list didn't load (${response.status}).`)
  return (await response.json()) as ThirdPartyList
}

/**
 * About → Open-source licenses (docs/third-party-licenses.md): the web app's packages, the server's, and the programs
 * next to it, each opening to its license texts. In the TV layout a row opens with A, and ↓ scrolls its text
 * (`data-tv-scroll`) before moving on.
 */
function LicensesPage() {
  const web = useQuery({
    queryKey: ["third-party", "web"],
    queryFn: webList,
    staleTime: Infinity,
  })
  const server = $api.useQuery("get", "/api/licenses", undefined, {
    staleTime: Infinity,
  })
  const [open, setOpen] = useState<string | null>(null)
  const toggle = (key: string) => setOpen(open === key ? null : key)

  return (
    <div className="flex max-w-3xl flex-col gap-6 p-4">
      <h1 className="text-sm font-semibold">Open-source licenses</h1>
      <Section
        name="web"
        title="Web app"
        list={web.data}
        error={web.error}
        open={open}
        onToggle={toggle}
      />
      <Section
        name="server"
        title="Server"
        list={server.data?.server}
        error={server.error}
        open={open}
        onToggle={toggle}
      />
      {server.data && server.data.programs.packages.length > 0 && (
        <Section
          name="programs"
          title="Programs"
          list={server.data.programs}
          error={null}
          open={open}
          onToggle={toggle}
        />
      )}
    </div>
  )
}

function Section({
  name,
  title,
  list,
  error,
  open,
  onToggle,
}: {
  name: string
  title: string
  list: ThirdPartyList | undefined
  error: unknown
  open: string | null
  onToggle: (key: string) => void
}) {
  return (
    <section className="flex flex-col gap-1" data-testid={`licenses-${name}`}>
      <h2 className="flex items-center gap-2 text-xs font-semibold">
        {title}
        {list && (
          <span className="font-normal text-muted-foreground tabular-nums">
            {list.packages.length}
          </span>
        )}
      </h2>
      {list ? (
        <ul className="flex flex-col">
          {list.packages.map((pkg) => {
            const key = `${name}:${pkg.name}@${pkg.version ?? ""}`
            return (
              <PackageRow
                key={key}
                pkg={pkg}
                texts={list.texts}
                open={open === key}
                onToggle={() => onToggle(key)}
              />
            )
          })}
        </ul>
      ) : error ? (
        <p className="text-xs text-destructive">
          {error instanceof Error ? error.message : "The list didn't load."}
        </p>
      ) : (
        <Spinner className="size-3.5 text-muted-foreground" />
      )}
    </section>
  )
}

function PackageRow({
  pkg,
  texts,
  open,
  onToggle,
}: {
  pkg: ThirdPartyPackage
  texts: Record<string, string>
  open: boolean
  onToggle: () => void
}) {
  const tv = useTv()
  return (
    <li className="flex flex-col">
      <button
        type="button"
        onClick={onToggle}
        aria-expanded={open}
        className="flex h-7 min-w-0 items-center gap-2 rounded-md px-2 text-left text-xs transition-colors hover:bg-muted/50"
      >
        <Icon
          icon={ChevronRightIcon}
          className={cn(
            "size-3 shrink-0 text-muted-foreground",
            open && "rotate-90"
          )}
        />
        <span className="truncate font-medium">{pkg.name}</span>
        {pkg.version && (
          <span className="shrink-0 text-muted-foreground tabular-nums">
            {pkg.version}
          </span>
        )}
        {pkg.license && (
          <span className="ml-auto shrink-0 pl-2 text-muted-foreground">
            {pkg.license}
          </span>
        )}
      </button>
      {open && (
        <div className="flex min-w-0 flex-col gap-1 pr-2 pb-2 pl-7">
          {pkg.url &&
            (tv ? (
              <span className="truncate text-[0.6875rem] text-muted-foreground">
                {pkg.url}
              </span>
            ) : (
              <a
                href={pkg.url}
                target="_blank"
                rel="noreferrer"
                className="truncate text-[0.6875rem] text-muted-foreground underline-offset-2 hover:text-foreground hover:underline"
              >
                {pkg.url}
              </a>
            ))}
          <pre
            tabIndex={0}
            data-tv-scroll
            className="max-h-[60vh] overflow-y-auto rounded-md bg-muted px-2 py-1 text-[0.6875rem] leading-4 whitespace-pre-wrap outline-none focus-visible:ring-2 focus-visible:ring-ring"
          >
            {pkg.texts.map((id) => texts[id]).join("\n\n――――\n\n")}
          </pre>
        </div>
      )}
    </li>
  )
}
