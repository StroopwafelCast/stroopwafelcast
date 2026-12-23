import type { ReactNode } from "react"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs"

// This row is inside the page's own tabs, a column on wide screens, whose styles reach in here.
const TRIGGER =
  "flex-none group-data-vertical/tabs:w-auto group-data-vertical/tabs:justify-center group-data-vertical/tabs:py-0.5 group-data-vertical/tabs:after:top-auto group-data-vertical/tabs:after:right-0 group-data-vertical/tabs:after:bottom-[-5px] group-data-vertical/tabs:after:left-0 group-data-vertical/tabs:after:w-auto"

export type PanelTab = {
  /** As in the address (`?part=`); the first tab has none. */
  part?: string
  label: ReactNode
  content: ReactNode
}

/** Tabs inside one of Administration's panels, in the row Live TV has. */
export function PanelTabs({
  tabs,
  part,
  onPart,
}: {
  tabs: PanelTab[]
  part: string | undefined
  onPart: (part: string | undefined) => void
}) {
  return (
    <Tabs
      className="gap-0"
      value={part ?? ""}
      onValueChange={(value) => onPart((value as string) || undefined)}
    >
      <div className="[scrollbar-width:none] overflow-x-auto border-b px-4 [&::-webkit-scrollbar]:hidden">
        <TabsList
          variant="line"
          className="h-10 group-data-vertical/tabs:h-10 group-data-vertical/tabs:flex-row"
        >
          {tabs.map((t) => (
            <TabsTrigger
              key={t.part ?? ""}
              value={t.part ?? ""}
              className={TRIGGER}
            >
              {t.label}
            </TabsTrigger>
          ))}
        </TabsList>
      </div>
      {tabs.map((t) => (
        <TabsContent key={t.part ?? ""} value={t.part ?? ""}>
          {t.content}
        </TabsContent>
      ))}
    </Tabs>
  )
}
