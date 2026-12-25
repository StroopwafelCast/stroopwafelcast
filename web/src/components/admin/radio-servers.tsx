import type { RadioTuner } from "@/api/client"
import { Icon } from "@/components/icon"
import { RadioServerIcon, SpyIcon } from "@/lib/icons"

/** The programs on other devices that share a radio. */
export type RadioProgram = NonNullable<RadioTuner["program"]>

export const RADIO_PROGRAMS: RadioProgram[] = [
  "RtlTcp",
  "SpyServer",
  "SoapySdr",
]

/** In Add ▾, and the name of a new one. */
export const RADIO_SERVERS: Record<
  RadioProgram,
  { title: string; name: string }
> = {
  RtlTcp: { title: "RTL-TCP server", name: "RTL-TCP" },
  SpyServer: { title: "SpyServer", name: "SpyServer" },
  SoapySdr: { title: "SoapySDR server", name: "SoapySDR" },
}

export function RadioProgramIcon({
  program,
  className,
}: {
  program: RadioProgram
  className?: string
}) {
  if (program === "SoapySdr") return <SoapyMark className={className} />
  return (
    <Icon
      icon={program === "SpyServer" ? SpyIcon : RadioServerIcon}
      className={className}
    />
  )
}

/** SoapySDR's own logo (docs/soapy_sdr_logo.png in its repo, Boost Software License 1.0), redrawn in the text's colour. */
function SoapyMark({ className }: { className?: string }) {
  return (
    <svg
      viewBox="2 -5 109 109"
      fill="currentColor"
      aria-hidden
      className={className}
    >
      <path
        fillRule="evenodd"
        d="M6 78C6 69 9 66 16 62.5C26 58 38 56.5 50 56.5C66 56.5 82 60 90 68.5C93 72 93 78 92 84C90 93 84 96.5 78 96.5C70 96.5 64 91.5 49 91.5C35 91.5 30 96.5 21 96.5C12 96.5 6 89 6 78ZM23.5 74.2A2 2 0 0 1 23 70.4Q37 65.5 51 67A2 2 0 0 1 51 71Q38 69.5 23.5 74.2Z"
      />
      <circle cx="84" cy="35.5" r="4.4" />
      <circle cx="72" cy="49" r="4.5" />
      <circle cx="89" cy="53.5" r="7.6" />
      <path
        fill="none"
        stroke="currentColor"
        strokeWidth="5.6"
        strokeLinecap="round"
        d="M64.5 14.5Q84 -1.5 104 14.5M70.5 21.3Q84 10.7 98 21.3M76.7 28.5Q84 21.5 92 28.5"
      />
    </svg>
  )
}
