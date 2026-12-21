import { cn } from "@/lib/utils"

/** How someone's antenna is connected; what the wizard shows depends on it. */
export type Antenna = "dipole" | "whip" | "dedicated" | "unsure"

/**
 * The antenna the way it should stand, with its measures. `flat`: a dipole with its arms left and right (FM), else
 * upright (DAB+). `length`: one arm, or a telescopic whip ("34 cm"); without it, no measures (a small picture).
 */
export function AntennaDrawing({
  antenna,
  flat = false,
  length,
  className,
}: {
  antenna: Antenna
  flat?: boolean
  length?: string
  className?: string
}) {
  return (
    <svg
      viewBox="0 0 120 120"
      className={cn("shrink-0 rounded-md bg-muted/50", className)}
      fill="none"
      strokeLinecap="round"
      aria-hidden
    >
      {antenna === "dipole" ? (
        <g transform={flat ? "rotate(90 60 60)" : undefined}>
          <path
            d="M60 10V54M60 66V110"
            className="stroke-primary"
            strokeWidth="3"
          />
          <path
            d="M60 60H18"
            className="stroke-muted-foreground"
            strokeWidth="1.5"
          />
          <circle cx="60" cy="60" r="6" className="fill-foreground" />
          {length && (
            <>
              <Measure from={10} to={54} />
              <Measure from={66} to={110} />
            </>
          )}
          {length &&
            [32, 88].map((y) => (
              <text
                key={y}
                x="80"
                y={y}
                transform={flat ? `rotate(-90 80 ${y})` : undefined}
                textAnchor={flat ? "middle" : "start"}
                dominantBaseline="central"
                dy={flat ? 4 : 0}
                className="fill-foreground text-[10px]"
              >
                {length}
              </text>
            ))}
        </g>
      ) : antenna === "whip" ? (
        <>
          <path d="M60 20V88" className="stroke-primary" strokeWidth="3" />
          <path d="M50 92H70" className="stroke-foreground" strokeWidth="8" />
          <path
            d="M20 100H100"
            className="stroke-muted-foreground"
            strokeWidth="3"
          />
          <path
            d="M74 92C90 92 84 112 104 112"
            className="stroke-muted-foreground"
            strokeWidth="1.5"
          />
          {length && (
            <>
              {" "}
              <Measure from={20} to={88} />
              <text
                x="80"
                y="54"
                dominantBaseline="central"
                className="fill-foreground text-[10px]"
              >
                {length}
              </text>
            </>
          )}
        </>
      ) : antenna === "unsure" ? (
        <>
          <path
            d="M44 46a16 16 0 1 1 24 14c-6 3.5-8 6-8 13"
            className="stroke-primary"
            strokeWidth="5"
          />
          <circle cx="60" cy="88" r="3.5" className="fill-primary" />
        </>
      ) : (
        <>
          <path d="M60 12V72" className="stroke-primary" strokeWidth="4" />
          <path
            d="M60 72V108"
            className="stroke-foreground"
            strokeWidth="2.5"
          />
          <path d="M44 108H76" className="stroke-foreground" strokeWidth="3" />
          <path
            d="M84 24a20 20 0 0 1 0 30M36 24a20 20 0 0 0 0 30M94 16a32 32 0 0 1 0 46M26 16a32 32 0 0 0 0 46"
            className="stroke-muted-foreground"
            strokeWidth="1.5"
          />
        </>
      )}
    </svg>
  )
}

function Measure({ from, to }: { from: number; to: number }) {
  return (
    <path
      d={`M70 ${from}H76M73 ${from}V${to}M70 ${to}H76`}
      className="stroke-muted-foreground"
      strokeWidth="1"
    />
  )
}
