import { Icon } from "@/components/icon"
import { SearchCommand } from "@/components/layout/search-command"
import { TaskIndicator } from "@/components/layout/task-indicator"
import { UserMenu } from "@/components/layout/user-menu"
import { useTheme } from "@/components/theme-provider"
import { Button } from "@/components/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu"
import { Separator } from "@/components/ui/separator"
import { SidebarTrigger } from "@/components/ui/sidebar"
import { MoonIcon, SunIcon, SystemIcon } from "@/lib/icons"

export function TopBar() {
  const { theme, setTheme } = useTheme()

  return (
    <header className="sticky top-0 z-20 flex h-10 shrink-0 items-center gap-2 border-b bg-background/95 px-2 backdrop-blur supports-backdrop-filter:bg-background/80">
      {/* Desktop: collapses the sidebar to its icons (Ctrl+B too). Phones: the sidebar is a drawer, and this opens it. */}
      <div className="flex items-center gap-2">
        <SidebarTrigger />
        <Separator
          orientation="vertical"
          className="mr-1 data-vertical:h-4 data-vertical:self-center"
        />
      </div>
      <div className="flex flex-1 justify-center">
        <SearchCommand />
      </div>
      <TaskIndicator />
      <DropdownMenu>
        <DropdownMenuTrigger
          render={<Button variant="ghost" size="icon" aria-label="Theme" />}
        >
          <Icon
            icon={
              theme === "light"
                ? SunIcon
                : theme === "dark"
                  ? MoonIcon
                  : SystemIcon
            }
          />
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end" className="w-36">
          <DropdownMenuRadioGroup
            value={theme}
            onValueChange={(v) => setTheme(v as typeof theme)}
          >
            <DropdownMenuRadioItem value="dark">Dark</DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="light">Light</DropdownMenuRadioItem>
            <DropdownMenuRadioItem value="system">System</DropdownMenuRadioItem>
          </DropdownMenuRadioGroup>
        </DropdownMenuContent>
      </DropdownMenu>
      <UserMenu />
    </header>
  )
}
