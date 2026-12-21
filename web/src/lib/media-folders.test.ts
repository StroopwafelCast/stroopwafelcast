import { describe, expect, it } from "vitest"
import { mediaFoldersFor } from "./media-folders"

describe("the folders in /media for a kind of media", () => {
  it("finds compose.yaml's names", () => {
    const folders = ["/media", "/media/films", "/media/music", "/media/series"]
    expect(mediaFoldersFor("Movies", folders)).toEqual(["/media/films"])
    expect(mediaFoldersFor("Shows", folders)).toEqual(["/media/series"])
    expect(mediaFoldersFor("Music", folders)).toEqual(["/media/music"])
  })

  it("finds other names, whatever their capitals, spaces and dashes", () => {
    expect(mediaFoldersFor("Movies", ["/media/Movies"])).toEqual([
      "/media/Movies",
    ])
    for (const name of ["TV Shows", "tv-shows", "TV_Series", "Series", "TV"])
      expect(mediaFoldersFor("Shows", [`/media/${name}`]), name).toEqual([
        `/media/${name}`,
      ])
  })

  it("puts the likeliest first", () => {
    expect(
      mediaFoldersFor("Movies", ["/media/Movies", "/media/Films"])
    ).toEqual(["/media/Films", "/media/Movies"])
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
