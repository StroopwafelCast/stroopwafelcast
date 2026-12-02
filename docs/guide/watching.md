# Watching

Films and episodes play in the browser on a computer, a phone (iPhone included) or a TV. Whatever the file is,
StroopwafelCast makes it play: see [Video conversion](video-conversion.md).

## Where you left off

- Stop a film or episode and **Resume** picks it up there, on any device. **From start** is next to it.
- A film counts as watched from 90% on; an episode from where its end credits start, when those are known.
- Home's **Continue watching** has what you're in the middle of, and **Next up** the next episode of the shows you
  watch. A show's Play button plays that next episode too.
- Right-click (or long-press) any poster or episode to mark it played or unplayed, or add it to your favourites.

Every person has their own history. See [People](users.md), also for bringing yours from Jellyfin, Emby or Plex.

## The player

| Key | |
|---|---|
| Space or K | Play or pause |
| ← / → | 10 seconds back or forward |
| ↑ / ↓ | Louder or softer |
| M | Sound off or on |
| F | Full screen |
| C | Subtitles on or off |
| S | Skip intro |
| PageUp / PageDown | Previous or next chapter |
| < / > | Slower or faster (0.5–2×) |

- **Subtitles:** the ones inside the file and the subtitle files next to it (see
  [Libraries](libraries.md#subtitle-files)). Text subtitles are drawn by the player; Blu-ray and DVD picture subtitles
  are drawn into the picture, which converts the film. In a series, the subtitles you pick stay on for the next
  episodes of that show, on every device.
- **Audio:** pick another sound track; one the browser can't play is converted.
- **Chapters:** marks on the seek bar and a Chapters menu, when the file has them.
- **Seek previews:** hover over or drag the seek bar to see a thumbnail of that moment, once the library has made them.
- **Skip intro and Up next:** while an episode's intro plays, a **Skip intro** button jumps past it. At the end credits
  the next episode comes up, with a countdown. Both are found from what a season's episodes have in common.
- On a touch screen a tap shows or hides the controls; it never pauses.

## Quality

The **Quality** menu is on **Auto**: the original, unless the connection can't carry it. Auto measures the connection
while it plays, steps down to a smaller size when the film doesn't fit through, and back up when it does. It remembers
the speed per network, so a phone on 4G starts small and at home starts at full size.

Picking a size yourself (1440p, 1080p, 720p or 480p, the ones below the film's own) converts the film to that size; this
device keeps that choice.

## On a phone

Everything works on phones, iPhones included. On an iPhone, full screen opens the iPhone's own player, with its own
subtitle menu.

## When a film won't play

The player tries the next way when one fails. When none works, it shows what it tried and what the browser supports.
Take a screenshot of that screen and [open an issue](https://github.com/StroopwafelCast/stroopwafelcast/issues) with
it, along with the logs (see [Install](install.md#logs)).
