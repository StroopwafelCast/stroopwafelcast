import { useMusic } from "@/components/music/music-player"
import { MusicBar } from "@/components/music/music-bar"
import { RadioBar } from "@/components/radio/radio-bar"
import { useRadio } from "@/components/radio/radio-player"

/**
 * The bar at the bottom of every page: the radio's while a station is on, else music's while there's a queue. One
 * plays at a time (starting one stops the other), so there's never two. Without either, pages still end above the
 * iPhone's home indicator (viewport-fit=cover runs them under it).
 */
export function PlayerBar() {
  const radio = useRadio()
  const music = useMusic()
  if (radio.station) return <RadioBar />
  if (music.current) return <MusicBar />
  return (
    <div aria-hidden className="h-[env(safe-area-inset-bottom)] shrink-0" />
  )
}
