# Black bars inside a video

- **What** (the user's ask, 2026-12-19): a wide film on a Blu-ray is a 16:9 frame with black bars in it. In a window wider than 16:9, the player fitted the frame, so the film had bars on all four sides. The players now fit the picture inside the bars. They cut nothing from the film. On a 16:9 screen nothing changes.
- **Where the picture is** (`Core/Trickplay/BlackBars.cs`): measured from the seek previews. They show every minute of the video, so the server does not read the file again. Videos with older previews get it too.
  - For each thumbnail: the first and last row and column with at least 3 pixels brighter than 24 of 255. WebP leaves noise below that.
  - The area is what all thumbnails fit in. One scene over the full frame keeps the full frame, so a film that mixes both shapes does not change.
  - A bar counts only if at least 25 % of the thumbnails reach its edge, because a dark film has no hard edge. The two bars together must be at least 3 % of the side. Fewer than 10 thumbnails with a picture say too little.
  - A thumbnail is 180 rows high. Thus up to 1 % of a bar can stay, and the picture itself is not cut.
- **When:** once all previews of a video are made, the first `GET /api/files/{id}/trickplay` measures it (about 0.1 s) and keeps it in `manifest.json`. The answer has `picture`: fractions of the frame, null without bars. Feature `picture-area`. A video without seek previews stays as it was.
- **The players:** `frameRect` (web `disc/picture-rect.ts`, the same in the app) gives the place of the frame when the picture fits the window. The web scales the video element with a transform (`useFrameRect`). The app gives the video view that size.
- **Subtitles:** a Blu-ray can put a line in the lower bar. `keptInside` moves a line that falls outside the window back into it. Subtitles that the server draws into the video can be in the bars too, so then the bars stay.
- **Downloads:** the app saves the seek previews and the area beside a download, so the bars also go away offline ([phone-app.md](phone-app.md)).
- **Not:** the full-screen player of the iPhone's browser.
- **Tests:** `BlackBarsTests`, vitest `picture-units.test.ts`, jest `picture-place.test.ts`.
- **Verified** (2026-12-19): on the previews of 1001 videos, the wide films had their edge in about 90 % of the thumbnails, and films with mixed shapes were left alone. An Ultra HD image and generated films in a headless browser and in the app on an emulator, with subtitles and seeks.
