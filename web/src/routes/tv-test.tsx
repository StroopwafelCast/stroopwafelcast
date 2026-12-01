import { useState } from "react"
import { createFileRoute, Link } from "@tanstack/react-router"
import { inputLogFlagged, setInputLogFlag } from "@/lib/tv/input-log"

/**
 * Dev only: the controller test page (M20). TV mode's own input is off here (`TvInput`), so the log
 * (`lib/tv/input-log.ts`, written to `data/tv-input.log` by the dev server) shows what the browser itself does with each
 * button; the line at the bottom left says what to press. "Log in the app too" keeps the log on in the whole app on this
 * device (until it's turned off here).
 */
export const Route = createFileRoute("/tv-test")({
  component: TvTest,
})

function TvTest() {
  const [inApp, setInApp] = useState(inputLogFlagged)
  if (!import.meta.env.DEV) return null
  return (
    <div className="flex min-h-svh flex-col gap-6 p-[3vw]">
      <h1 className="text-lg font-semibold">Controller test</h1>
      <div className="grid w-fit grid-cols-4 gap-3">
        {Array.from({ length: 12 }, (_, i) => (
          <button
            key={i}
            type="button"
            className="h-16 w-40 rounded-md bg-muted text-sm focus:outline-4 focus:outline-white"
          >
            Button {i + 1}
          </button>
        ))}
      </div>
      <div className="flex gap-3">
        <input
          placeholder="Text field"
          className="h-10 w-80 rounded-md border bg-background px-3 text-sm focus:outline-4 focus:outline-white"
        />
        <Link
          to="/"
          className="flex h-10 items-center rounded-md bg-muted px-4 text-sm focus:outline-4 focus:outline-white"
        >
          Home
        </Link>
        <button
          type="button"
          onClick={() => {
            setInputLogFlag(!inApp)
            setInApp(!inApp)
          }}
          className="h-10 rounded-md bg-muted px-4 text-sm focus:outline-4 focus:outline-white"
        >
          Log in the app too: {inApp ? "on" : "off"}
        </button>
      </div>
      {/* Tall enough to scroll, to see what the sticks and triggers scroll. */}
      <div className="h-[150vh] rounded-md border border-dashed" />
    </div>
  )
}
