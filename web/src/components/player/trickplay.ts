import type { Schemas } from "@/api/client"

/** A video's seek previews: `count` of `total` thumbnails made, one per `interval` seconds, in sheets of columns × rows. */
export type Trickplay = Schemas["TrickplayInfo"]

/** Where a thumbnail is: its sheet's URL and size, and its place in it (pixels of the sheet). */
export type Thumbnail = {
  url: string
  x: number
  y: number
  width: number
  height: number
  sheetWidth: number
  sheetHeight: number
}

/** Whether every thumbnail is made (the player stops asking). */
export function complete(info: Trickplay) {
  return info.count >= info.total
}

/** A sheet's URL: the version (the file's stamp) makes it cacheable for good. `title`: a disc's ("1:2"). */
export function sheetUrl(
  fileId: string,
  info: Trickplay,
  sheet: number,
  title?: string
) {
  const url = `/api/files/${fileId}/trickplay/${sheet}.webp?v=${encodeURIComponent(info.version)}`
  return title ? `${url}&title=${encodeURIComponent(title)}` : url
}

/** How many sheets are made so far. */
export function sheetsMade(info: Trickplay) {
  return Math.ceil(info.count / (info.columns * info.rows))
}

/** The thumbnail for `seconds` into the video (a disc's `title`), or null when it isn't made yet. */
export function tileAt(
  fileId: string,
  info: Trickplay,
  seconds: number,
  title?: string
): Thumbnail | null {
  if (info.interval <= 0 || info.count <= 0) return null
  const index = Math.min(
    info.total - 1,
    Math.max(0, Math.floor(seconds / info.interval))
  )
  if (index >= info.count) return null
  const perSheet = info.columns * info.rows
  const sheet = Math.floor(index / perSheet)
  const inSheet = index % perSheet
  // The last sheet is only as tall as its rows.
  const tiles = Math.min(perSheet, info.total - sheet * perSheet)
  return {
    url: sheetUrl(fileId, info, sheet, title),
    x: (inSheet % info.columns) * info.width,
    y: Math.floor(inSheet / info.columns) * info.height,
    width: info.width,
    height: info.height,
    sheetWidth: info.columns * info.width,
    sheetHeight: Math.ceil(tiles / info.columns) * info.height,
  }
}
