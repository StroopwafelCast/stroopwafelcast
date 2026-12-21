import { describe, expect, it } from "vitest"
import { mediaFoldersFor } from "./media-folders"

describe("the folders in /media for a kind of media", () => {
  it("finds compose.yaml's names", () => {
    const folders = ["/media", "/media/movies", "/media/music", "/media/shows"]
    expect(mediaFoldersFor("Movies", folders)).toEqual(["/media/movies"])
    expect(mediaFoldersFor("Shows", folders)).toEqual(["/media/shows"])
    expect(mediaFoldersFor("Music", folders)).toEqual(["/media/music"])
  })

  it("finds other names, whatever their capitals, spaces and dashes", () => {
    for (const name of ["Movies", "films", "Film"])
      expect(mediaFoldersFor("Movies", [`/media/${name}`]), name).toEqual([
        `/media/${name}`,
      ])
    for (const name of ["TV Shows", "tv-shows", "TV_Series", "Series", "TV"])
      expect(mediaFoldersFor("Shows", [`/media/${name}`]), name).toEqual([
        `/media/${name}`,
      ])
  })

  it("puts the likeliest first", () => {
    expect(
      mediaFoldersFor("Movies", ["/media/Movies", "/media/Films"])
    ).toEqual(["/media/Movies", "/media/Films"])
  })

  it("leaves the rest alone", () => {
    expect(
      mediaFoldersFor("Movies", [
        "/media",
        "/media/Holiday films",
        "/media/archive/films",
        "/films",
        "/config/films",
      ])
    ).toEqual([])
    expect(mediaFoldersFor("Recordings", ["/media/recordings"])).toEqual([])
  })
})
