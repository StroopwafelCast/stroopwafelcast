# Music apps

Phone music apps that speak Subsonic play your Music library and your radio stations, with downloads for offline
listening, CarPlay and the lock screen: [Amperfy](https://github.com/BLeeEZ/amperfy) (free), play:Sub or Substreamer
on iPhone, [Symfonium](https://symfonium.app/) on Android.

1. In StroopwafelCast: your name in the top bar → **Subsonic API…** → **Make an app password**. It's a separate
   password because Subsonic apps sign in with an outdated scheme (MD5) that needs the server to be able to read the
   password. Your account password is only stored as a secure hash, so it can't be used there.
2. In the app, add a Subsonic server: the **Server** and **Username** shown there, and the app password.

Each person makes their own.

- **New password** stops the old one at once; **Turn off** stops apps signing in.
- An administrator can turn music apps off for everyone under Administration → **Music**.
- An app's streaming quality setting (for 4G) gets songs converted to that bitrate. Formats phones don't play (WMA,
  APE, WavPack) are converted too.
- **Radio:** the app lists your radio stations under Internet radio, favourites first.
- **Even loudness:** apps that support ReplayGain (Amperfy, …) get each song's and album's loudness, the same as the
  player's [even loudness](music.md#even-loudness). Switch ReplayGain on in the app's settings.
- **Lyrics:** apps that show lyrics (Symfonium, Amperfy, …) get the same [lyrics](music.md#lyrics) as the player, synced
  where known.

## Away from home

The app needs the same address as the browser. Behind a reverse proxy, `/rest` is passed on like the rest; use HTTPS
there (see [Away from home](away-from-home.md)). Radio stations play from links that name the address the app used, so
the proxy passes the `Host` header on, or sets `X-Forwarded-Host`.
