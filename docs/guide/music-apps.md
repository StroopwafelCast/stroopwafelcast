# Music apps

Phone music apps that support Subsonic can play your Music library and your radio stations. They also have downloads for
offline use, CarPlay and the lock screen. On iPhone, use [Amperfy](https://github.com/BLeeEZ/amperfy) (free), play:Sub or
Substreamer. On Android, use [Symfonium](https://symfonium.app/).

1. In StroopwafelCast, go to your name in the top bar → **Account…** → **Subsonic API** → **Make an app password**.
2. In the app, add a Subsonic server. Use the **Server** and **Username** from that page, and the app password.

Each person makes their own app password. It is different from your account password for a reason. Subsonic apps sign in
with an old method (MD5), and the server must be able to read the password for this method. StroopwafelCast stores your
account password only as a secure hash, so the apps cannot use it.

- **New password** stops the old password immediately. **Turn off** stops the sign-in of apps.
- An administrator can turn off music apps for everyone in Administration → **Music**. This page also shows who has an
  app password, and the app that each person last used. **Turn off** removes the app password of one person.
- If you set a streaming quality in the app (for 4G), StroopwafelCast converts songs to that bitrate. It also converts
  formats that phones cannot play (WMA, APE, WavPack).
- **Radio:** the app shows your radio stations under Internet radio, with your favourites first.
- **Even loudness:** apps that support ReplayGain (Amperfy, …) get the loudness of each song and album. The player uses
  the same values for [even loudness](music.md#even-loudness). Turn on ReplayGain in the settings of the app.
- **Lyrics:** apps that show lyrics (Symfonium, Amperfy, …) get the same [lyrics](music.md#lyrics) as the player. The
  lyrics are synced if StroopwafelCast has synced lyrics.

## Away from home

The app needs the same address as the browser. If you use a reverse proxy, it must pass on `/rest` as it does all other
paths. Use HTTPS there (see [Away from home](away-from-home.md)). The links of radio stations contain the address that the
app used. Thus, the proxy must pass on the `Host` header or set `X-Forwarded-Host`.
