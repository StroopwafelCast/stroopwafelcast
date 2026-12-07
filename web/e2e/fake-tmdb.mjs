// A tiny stand-in for api.themoviedb.org and image.tmdb.org, for the headless walkthrough (scripts/e2e.sh).
// Serves invented data for the e2e media: "Big Buck (2008)" matches by search, "Second Movie (2010)" doesn't (so it
// shows up under Needs attention and gets identified by IMDb id), "Example Show" has two seasons.
//   PORT=5191 IMAGE=/path/to/poster.jpg node e2e/fake-tmdb.mjs
import { readFileSync } from "node:fs"
import { createServer } from "node:http"

const port = Number(process.env.PORT ?? 5191)
const image = process.env.IMAGE ? readFileSync(process.env.IMAGE) : null

const credits = (cast, crew = []) => ({ cast, crew })
const person = (id, name, character, order) => ({
  id,
  name,
  character,
  order,
  profile_path: `/person-${id}.jpg`,
})

const bunny = {
  id: 10378,
  imdb_id: "tt1254207",
  title: "Big Buck Bunny",
  original_title: "Big Buck Bunny",
  original_language: "en",
  overview:
    "A large and lovable rabbit deals with three tiny bullies, led by a flying squirrel.",
  tagline: "One big rabbit.",
  release_date: "2008-04-10",
  runtime: 10,
  vote_average: 6.4,
  vote_count: 900,
  status: "Released",
  genres: [{ id: 16, name: "Animation" }],
  production_companies: [{ id: 1, name: "Blender Foundation" }],
  poster_path: "/bunny.jpg",
  backdrop_path: "/bunny-backdrop.jpg",
  belongs_to_collection: {
    id: 4242,
    name: "Test Films Collection",
    poster_path: "/collection.jpg",
    backdrop_path: "/collection-backdrop.jpg",
  },
  credits: credits(
    [
      person(1, "Ada Actor", "Bunny", 0),
      person(2, "Ben Player", "Squirrel", 1),
    ],
    [{ id: 3, name: "Dee Director", job: "Director", department: "Directing" }]
  ),
  images: {
    posters: [
      {
        file_path: "/bunny.jpg",
        iso_639_1: "en",
        width: 600,
        height: 900,
        vote_average: 5,
        vote_count: 2,
      },
    ],
    backdrops: [
      {
        file_path: "/bunny-backdrop.jpg",
        iso_639_1: null,
        width: 1280,
        height: 720,
        vote_average: 5,
        vote_count: 2,
      },
    ],
    logos: [],
  },
  release_dates: {
    results: [
      { iso_3166_1: "US", release_dates: [{ certification: "PG", type: 3 }] },
    ],
  },
  external_ids: { imdb_id: "tt1254207" },
  translations: { translations: [] },
}

const leon = {
  ...bunny,
  id: 101,
  imdb_id: "tt0110413",
  belongs_to_collection: {
    id: 4242,
    name: "Test Films Collection",
    poster_path: "/collection.jpg",
    backdrop_path: "/collection-backdrop.jpg",
  },
  title: "Léon: The Professional",
  original_title: "Léon",
  original_language: "fr",
  overview: "A professional assassin rescues a young girl.",
  tagline: "If you want a job done well, hire a professional.",
  release_date: "1994-09-14",
  runtime: 110,
  genres: [{ id: 80, name: "Crime" }],
  poster_path: "/leon.jpg",
  credits: credits(
    [person(4, "Jean Actor", "Léon", 0)],
    [{ id: 5, name: "Luc Director", job: "Director", department: "Directing" }]
  ),
  images: {
    posters: [
      {
        file_path: "/leon.jpg",
        iso_639_1: "en",
        width: 600,
        height: 900,
        vote_average: 5,
        vote_count: 2,
      },
    ],
    backdrops: [],
    logos: [],
  },
  external_ids: { imdb_id: "tt0110413" },
}

const episode = (season, number, name) => ({
  season_number: season,
  episode_number: number,
  name,
  overview: `${name}: what happens in S${season}E${number}.`,
  air_date: `2015-0${season}-${String(number).padStart(2, "0")}`,
  runtime: 25,
  vote_average: 7,
  vote_count: 10,
  still_path: `/still-${season}-${number}.jpg`,
})

const show = {
  id: 9001,
  name: "Example Show",
  original_name: "Example Show",
  original_language: "en",
  overview: "A show that exists only for tests.",
  first_air_date: "2015-01-01",
  last_air_date: "2016-02-01",
  status: "Ended",
  vote_average: 7.5,
  vote_count: 100,
  episode_run_time: [25],
  genres: [{ id: 35, name: "Comedy" }],
  networks: [{ id: 1, name: "Test Network" }],
  created_by: [{ id: 6, name: "Cara Creator", profile_path: null }],
  poster_path: "/show.jpg",
  backdrop_path: "/show-backdrop.jpg",
  seasons: [
    { season_number: 0, name: "Specials", episode_count: 1 },
    { season_number: 1, name: "Season 1", episode_count: 2 },
    { season_number: 2, name: "Season 2", episode_count: 1 },
  ],
  aggregate_credits: {
    cast: [
      {
        id: 7,
        name: "Sam Star",
        profile_path: "/person-7.jpg",
        order: 0,
        total_episode_count: 3,
        roles: [{ character: "The Lead", episode_count: 3 }],
      },
    ],
    crew: [],
  },
  images: {
    posters: [
      {
        file_path: "/show.jpg",
        iso_639_1: "en",
        width: 600,
        height: 900,
        vote_average: 5,
        vote_count: 2,
      },
    ],
    backdrops: [
      {
        file_path: "/show-backdrop.jpg",
        iso_639_1: null,
        width: 1280,
        height: 720,
        vote_average: 5,
        vote_count: 2,
      },
    ],
    logos: [],
  },
  content_ratings: { results: [{ iso_3166_1: "US", rating: "TV-PG" }] },
  external_ids: { imdb_id: "tt9999001", tvdb_id: 999001 },
  translations: { translations: [] },
}
const seasons = {
  0: {
    season_number: 0,
    name: "Specials",
    air_date: "2015-06-01",
    poster_path: null,
    episodes: [
      {
        ...episode(1, 1, "Behind It All"),
        season_number: 0,
        air_date: "2015-06-01",
      },
    ],
  },
  1: {
    season_number: 1,
    name: "Season 1",
    air_date: "2015-01-01",
    poster_path: "/show-s1.jpg",
    episodes: [episode(1, 1, "Pilot"), episode(1, 2, "The Second One")],
  },
  2: {
    season_number: 2,
    name: "Season 2",
    air_date: "2016-01-01",
    poster_path: null,
    episodes: [episode(2, 1, "Season Two Opener")],
  },
}

function results(list) {
  return { results: list, page: 1, total_results: list.length }
}

function route(url) {
  const path = url.pathname
  const query = url.searchParams.get("query") ?? ""
  if (path === "/3/search/movie")
    return results(
      /^big buck/i.test(query)
        ? [
            {
              id: 10378,
              title: "Big Buck Bunny",
              original_title: "Big Buck Bunny",
              release_date: "2008-04-10",
              poster_path: "/bunny.jpg",
              popularity: 5,
            },
          ]
        : []
    )
  if (path === "/3/search/tv")
    return results(
      /^example show/i.test(query)
        ? [
            {
              id: 9001,
              name: "Example Show",
              original_name: "Example Show",
              first_air_date: "2015-01-01",
              poster_path: "/show.jpg",
              popularity: 3,
            },
          ]
        : []
    )
  if (path === "/3/find/tt0110413")
    return {
      movie_results: [
        {
          id: 101,
          title: leon.title,
          original_title: leon.original_title,
          release_date: leon.release_date,
          poster_path: "/leon.jpg",
          overview: leon.overview,
        },
      ],
      tv_results: [],
    }
  if (path.startsWith("/3/find/")) return { movie_results: [], tv_results: [] }
  if (path === "/3/configuration") return { images: {} } // Metadata fetching tries a new key
  if (path === "/3/person/1")
    return {
      id: 1,
      name: "Ada Actor",
      biography:
        "Ada Actor is an invented actor who only exists in StroopwafelCast's tests.",
      birthday: "1980-02-03",
      deathday: null,
      place_of_birth: "Testville",
      profile_path: "/person-1.jpg",
      translations: { translations: [] },
    }
  if (path === "/3/collection/4242")
    return {
      id: 4242,
      name: "Test Films Collection",
      overview: "Two invented films that belong together.",
      parts: [{ id: 10378 }, { id: 101 }, { id: 4243 }],
      translations: { translations: [] },
    }
  if (path === "/3/movie/10378") return bunny
  if (path === "/3/movie/101") return leon
  if (path === "/3/tv/9001") {
    const appended = {}
    for (const part of (url.searchParams.get("append_to_response") ?? "").split(
      ","
    )) {
      const m = /^season\/(\d+)$/.exec(part)
      if (m && seasons[m[1]]) appended[part] = seasons[m[1]]
    }
    return { ...show, ...appended }
  }
  return null
}

createServer((req, res) => {
  const url = new URL(req.url, `http://localhost:${port}`)
  if (url.pathname.startsWith("/t/p/")) {
    if (!image) {
      res.writeHead(404).end()
      return
    }
    res.writeHead(200, { "content-type": "image/jpeg" }).end(image)
    return
  }
  const body = route(url)
  if (!body) {
    res
      .writeHead(404, { "content-type": "application/json" })
      .end('{"status_code":34}')
    return
  }
  res
    .writeHead(200, { "content-type": "application/json" })
    .end(JSON.stringify(body))
}).listen(port, () => console.log(`fake TMDB on ${port}`))
