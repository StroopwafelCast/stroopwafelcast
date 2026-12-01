import { createFileRoute, Link } from "@tanstack/react-router"
import { $api } from "@/api/client"
import { Wordmark } from "@/components/layout/logo"

export const Route = createFileRoute("/_app/about")({
  component: AboutPage,
})

/** About StroopwafelCast, with the attribution TMDB's terms ask for and the way to the open-source licenses. */
function AboutPage() {
  const health = $api.useQuery("get", "/api/health", undefined, {
    staleTime: Infinity,
  })
  return (
    <div className="flex max-w-2xl flex-col gap-6 p-4">
      <div className="flex flex-col items-start gap-2">
        <h1>
          <Wordmark className="h-8" />
        </h1>
        <span className="text-xs text-muted-foreground">
          A self-hosted media server for movies, TV and radio.
          {health.data && (
            <span className="tabular-nums" data-testid="app-version">
              {" "}
              Version {health.data.version}
              {health.data.commit && ` · ${health.data.commit}`}
            </span>
          )}
        </span>
      </div>

      <section className="flex flex-col gap-2 rounded-md border p-3">
        <h2 className="text-xs font-semibold">Metadata</h2>
        <p className="text-xs/relaxed text-muted-foreground">
          Titles, descriptions, cast, ratings and artwork come from{" "}
          <a
            href="https://www.themoviedb.org/"
            target="_blank"
            rel="noreferrer"
            className="font-medium text-foreground underline-offset-2 hover:underline"
          >
            The Movie Database (TMDB)
          </a>
          , in each library&apos;s language. Artwork stored next to your media
          is used first.
        </p>
        <p className="text-xs text-muted-foreground" data-testid="tmdb-notice">
          This product uses the TMDB API but is not endorsed or certified by
          TMDB.
        </p>
      </section>

      <section className="flex flex-col items-start gap-2 rounded-md border p-3">
        <h2 className="text-xs font-semibold">Open source</h2>
        <Link
          to="/about/licenses"
          className="text-xs font-medium underline-offset-2 hover:underline"
        >
          Open-source licenses
        </Link>
      </section>
    </div>
  )
}
