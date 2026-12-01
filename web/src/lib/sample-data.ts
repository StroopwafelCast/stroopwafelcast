// Deterministic fake library data for the kitchen sink (dev only).

const A = [
  "Silent",
  "Last",
  "Crimson",
  "Hidden",
  "Broken",
  "Golden",
  "Northern",
  "Electric",
  "Paper",
  "Iron",
  "Midnight",
  "Glass",
  "Velvet",
  "Hollow",
  "Wild",
]
const B = [
  "Harbor",
  "Signal",
  "Empire",
  "Garden",
  "Frontier",
  "Machine",
  "River",
  "Station",
  "Kingdom",
  "Orchard",
  "Horizon",
  "Lantern",
  "Circuit",
  "Archive",
  "Season",
]
const GENRES = [
  "Drama",
  "Comedy",
  "Action",
  "Thriller",
  "Sci-Fi",
  "Animation",
  "Documentary",
  "Family",
  "Crime",
  "Adventure",
]

function rng(seed: number) {
  return () => {
    seed = (seed * 1664525 + 1013904223) % 4294967296
    return seed / 4294967296
  }
}

export type SampleMovie = {
  id: number
  title: string
  year: number
  rating: number
  runtime: number
  genres: string[]
  added: Date
  played: boolean
  progress?: number
}

export function sampleMovies(count: number): SampleMovie[] {
  const r = rng(42)
  return Array.from({ length: count }, (_, i) => {
    const title = `${r() < 0.4 ? "The " : ""}${A[Math.floor(r() * A.length)]} ${B[Math.floor(r() * B.length)]}${r() < 0.15 ? ` ${2 + Math.floor(r() * 3)}` : ""}`
    const g = new Set([
      GENRES[Math.floor(r() * GENRES.length)],
      GENRES[Math.floor(r() * GENRES.length)],
    ])
    const played = r() < 0.3
    return {
      id: i + 1,
      title,
      year: 1970 + Math.floor(r() * 56),
      rating: Math.round((4 + r() * 5) * 10) / 10,
      runtime: 80 + Math.floor(r() * 90),
      genres: [...g],
      added: new Date(
        Date.UTC(2024, 0, 1) + Math.floor(r() * 1000) * 86_400_000
      ),
      played,
      progress: !played && r() < 0.2 ? 0.1 + r() * 0.8 : undefined,
    }
  })
}

export const sampleEpisodes = [
  {
    number: "E01",
    title: "Pilot",
    runtimeMinutes: 58,
    airDate: "12 Mar 2019",
    played: true,
    overview:
      "A routine night shift turns into something nobody on the team is prepared for, and a decision made in seconds will echo for years.",
  },
  {
    number: "E02",
    title: "The Long Night",
    runtimeMinutes: 51,
    airDate: "19 Mar 2019",
    progress: 0.42,
    overview:
      "Questions mount as officials gather. Two engineers are sent back into the building to find out what really happened.",
  },
  {
    number: "E03",
    title: "Open Wide",
    runtimeMinutes: 49,
    airDate: "26 Mar 2019",
    overview:
      "With the city evacuated, a small team volunteers for a mission that may cost them everything.",
  },
  {
    number: "E04–E05",
    title: "Double Feature",
    runtimeMinutes: 96,
    airDate: "2 Apr 2019",
    overview:
      "A two-part story told in one file: the investigation moves to the capital while the cleanup continues.",
  },
  {
    number: "E06",
    title: "Aftermath",
    runtimeMinutes: 62,
    airDate: "9 Apr 2019",
    overview: "The trial begins.",
  },
]
