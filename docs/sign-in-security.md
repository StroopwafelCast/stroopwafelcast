# Sign-in security (servers on the internet)

- **What** (the user's ask, 2026-12-03, for a demo server the Xbox Store's reviewer signs in to: a fresh VPS, the image behind Caddy with HTTPS): bots try passwords on anything open to the internet. Before this, password sign-in was 10 tries a minute per address (the `login` rate limit), so a botnet over many addresses wasn't limited at all, nothing was logged, setup was open until the first account, and anyone could start sign-in codes.
- **The user's choices:** sign-in codes and administrators' passwords at home only by default, each with a setting in Administration → **Users** → **Security**, shown as radio buttons with a line under each option (the user's ask); passwords of at least 12 characters (the user's call, 2026-12-03; 8 before) and common ones refused (a list in the app, offline); away from home, signing in needs HTTPS. A VPS has no home network, so setup away from home takes a code from the log, `HomeNetworks=none` makes no one home, and devices that signed in before are never paused.

## The home network

- `Api/Infrastructure/HomeNetwork.cs` decides from `Connection.RemoteIpAddress` after `UseForwardedHeaders`, so behind a believed proxy (`KnownProxies`) it's the client the proxy names. `StroopwafelCast:HomeNetworks` (`StroopwafelCastOptions`): `private` (default: KnownProxies' private list, loopback, link-local and Tailscale's `100.64.0.0/10`), a list that may include `private` (`private, 2a02:a46::/64`), or `none`. Parsed by `NetworkList.Parse` (in `KnownProxies.cs`; KnownProxies takes `private` inside a list too now); resolved at startup, so a wrong value stops the start.
- **It fails open** when everyone arrives from one private address: Docker's userland proxy (IPv6 on a host whose Docker has no IPv6, or a published port reached from the host), or a proxy that doesn't send `X-Forwarded-For`. Then everyone is "home". The Sign-in tab shows **This device: {address} · Your network / Outside your network**: open it from a phone on 4G to check. On a VPS, `none` takes the question away.
- **IPv6 at home:** a device that reaches the server by a global IPv6 address (a hostname with an AAAA record) is outside. Open it by its IPv4 address at home, or add the prefix to `HomeNetworks`.
- `Request.IsHttps` is the HTTPS test (`X-Forwarded-Proto` from a believed proxy sets it).

## What's kept for home

| | At home | Away from home |
|---|---|---|
| First-run setup (`POST /api/setup`) | as before | HTTPS and the setup code (`SetupCode`), else 403 / 400 on `setupCode` |
| Password sign-in (`POST /api/auth/login`) | as before | HTTPS (403 "Away from home, sign in over HTTPS."), the account not paused, administrators only with "From anywhere" |
| The phone app's token (`POST /api/auth/token`, [Phone app](phone-app.md)) | as before | the same as password sign-in (the checks are shared) |
| Sign-in through a provider (`POST /api/auth/provider`, [Signing in through a provider](sign-in-provider.md)) | as before | HTTPS, administrators only with "From anywhere" |
| New sign-in code (`POST /api/auth/codes`) | as before | HTTPS and "From anywhere" (403 "Signing in with a code only works at home. Use a password."); at most 50 of the 100 waiting codes |
| Approving a code, music apps, sessions | unchanged | unchanged |

- `GET /api/setup/status` also says `atHome` and `codeSignIn` (codes offered to this device): the setup page asks for the setup code away from home, and the sign-in page opens on a code in the TV layout, and shows "Sign in with a code", only when codes are offered.
- **A session goes anywhere:** the rules are for signing in. An administrator signed in at home (or over Tailscale) stays signed in away (30 days sliding).

## Administrators away from home

- Two-factor authentication, who must have it, and the choice **From anywhere with two-factor authentication** for administrators: [Two-factor authentication](two-factor.md).
- `SignInSettings.AdminsFromAnywhere` (default off). The password is checked first, then a right password for an administrator away from home is treated as a wrong one: the same 401, counted towards the pause, so a bot can't tell it guessed right. The log says `Refused administrator {Username} from {Address}: administrators sign in at home only (Administration → Users → Security)`. Away from home with the setting off, every 401 reads "Invalid username or password. Administrators can only sign in at home." (the rule isn't secret; which accounts are administrators is).

## The pause (`Api/Auth/SignInGuard.cs`, in memory)

- Wrong passwords per normalized username: every name tried, unknown ones too, so a pause doesn't say which accounts exist. Only from outside the home network and on devices without the account's mark (below).
- 5 wrong in 15 minutes pause that name's password sign-in from such devices for 15 minutes; each later pause doubles (30 min, 1 h … at most 24 h) until 24 h go by without a wrong password. While paused the password isn't checked: 429 "Too many wrong passwords for this account. Try again later." A success doesn't reset anything (the owner at home would otherwise hand bots fresh tries).
- Bounded: 10,000 names, swept every 1,000 failures (quiet ones go; past the bound, the longest quiet).
- Also keeps the last 100 failed sign-ins (password and music app: time, name, address, home or not, paused) for the Sign-in tab. A restart forgets all of it.
- Why per name and not per address: the per-address limits (`login`, 10 a minute) stay, but a botnet has thousands of addresses; one account gets ~5 guesses per pause instead.

## Known devices (`Api/Auth/KnownDevices.cs`)

- Cookie `stroopwafelcast.device` (HttpOnly, Lax, Secure on HTTPS, 400 days), DataProtection purpose `StroopwafelCast.KnownDevice.v1` over the ids of the last 10 people who signed in on that browser. Set on every sign-in: password, an approved code's poll, setup. It outlives signing out.
- It also decides if a sign-in is on a new device, for the notice to administrators ([Devices](devices.md)).
- It grants nothing by itself: it only keeps the device out of that account's pause. So bots guessing a name can't lock its owner out, even on a VPS with no home. It doesn't lift the administrator rule.

## The setup code (`Api/Auth/SetupCode.cs`)

- 12 characters from the sign-in code alphabet (~59 bits), made at startup, in memory. While no account exists, the start logs `No account yet: set StroopwafelCast up from your own network, or from anywhere with the setup code XXXX-XXXX-XXXX` (category `StroopwafelCast.SignIn`, Warning). Typed any way (case, dashes, spaces); `FixedTimeEquals`. `POST /api/setup` has the `login` rate limit now.

## Password hashes (`Api/Auth/PasswordHashing.cs`)

- PBKDF2 with HMAC-SHA512 and a random salt (`PasswordHasher` of ASP.NET Core Identity), with **250,000 iterations** (the user's call, 2026-12-22). The default is 100,000, and OWASP advises 210,000.
- An older hash still works. The next password sign-in replaces it (`SuccessRehashNeeded`). Sessions stay.
- The check for an unknown username uses the same number, so the response time does not show which usernames exist.

## Common passwords (`Api/Auth/CommonPasswords.cs`)

- SecLists' `Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt` (MIT; commit `913b327`), the entries of 12+ characters (shorter ones are refused anyway), lower-cased with Python's `str.lower`, deduplicated and sorted: 1,197 lines (`password1234`, `qwertyuiop12`), gzipped into the assembly as `CommonPasswords.txt.gz` (9 KB, `Auth/common-passwords.txt.gz`). The plan named the top-10k list; only 10 of its entries are 12+ characters, so the 100k list. Read through on each check (passwords are set rarely): no memory held.
- `UserRules.ValidatePassword(errors, password, field, username)`: at least 12 (`MinPasswordLength`), not the username (ignoring case), not on the list (ignoring case): "That password is too common. Choose another." Setup, adding a user, an administrator's reset, changing your own. Existing passwords keep working.
- About → Open-source licenses lists it under Server as "SecLists (common passwords)" (`ThirdPartyNotices.AddData`, the MIT text with Daniel Miessler's copyright).

## Logs (category `StroopwafelCast.SignIn`)

Lines that stay the same, for fail2ban or CrowdSec (the guide's filter matches `(outside`):
- `Sign-in failed for {Username} from {Address} (outside|home|outside, paused)` (Warning)
- `Music app sign-in failed for {Username|(API key)} from {Address} (outside|home)` (Warning; only when a password or key was checked, not while `SubsonicThrottle` blocks the address, so at most 10 a minute per address)
- `Setup refused from {Address}: wrong setup code` (Warning)
- `Refused {Person} of {Provider} from {Address} ({Where}): not linked to an account`, `Sign-in through {Provider} doesn't work: {Problem}` (Warning)
- `Paused password sign-in for {Username} from outside until {Until}: too many wrong passwords` (Warning)
- `Signed {Username} in from {Address} ({Where})`, `Signed {Username} in on {Device} from {Address} with a code`, `Signed {Username} in on {Device} from {Address} ({Where}) in the app`, `Set up by {Username} from {Address}` (Information)

Typed usernames are logged with control characters replaced (no forged lines) and cut at 64 (`SignInLog.Name`). `Infrastructure/OneLineValues` does this for every value in every log message, also file names: a line break becomes ` | `, another control character a space. CodeQL does not see that, so its "Log entries created from user input" is a false positive here; the address is the client's, IPv4 unwrapped.

## Administration → Users → Security

- `GET /api/admin/sign-in` (admins): `settings`, `you` (address, atHome), `paused` (key, username, until, pauses), `failures` (newest first). `PUT /api/admin/sign-in` the settings (`ServerSetting` `signIn`, `SignInSettingsStore`, cached). `POST /api/admin/sign-in/unpause {key}`: 204, 404 when it isn't paused.
- `components/admin/sign-in-panel.tsx`, and `users-tabs.tsx` (on `panel-tabs.tsx`, the row of tabs inside a panel, also for Live TV's Recording), which has the four tabs of Administration → Users (the user's ask): Users, Security, Authentication provider and Failed sign-ins. The address keeps the tab as `?part=`, so linking comes back to Authentication provider. The old `?tab=sign-in` opens Security. Refetched every 10 s.
  - **Security** (`?part=security`): This device, and four radio groups (shadcn `radio-group`, added for this) saved as picked.
  - **Authentication provider** (`?part=provider`): [Signing in through a provider](sign-in-provider.md). Saving **StroopwafelCast authentication** removes the provider, after a question.
  - **Failed sign-ins** (`?part=failed`): Paused accounts with Unpause (when any), and the list (When, Name, Address, Where, With). The tab shows how many accounts are paused.

## Other hardening

- **Headers** (`Infrastructure/SecurityHeadersMiddleware.cs`, right after `UseForwardedHeaders`; only those a response hasn't set, so the live proxy's `CSP: sandbox` stays): `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`, a `Content-Security-Policy` that runs scripts only from the app's own files (`script-src 'self'`, so HTML that got into a page from a title or a name runs nothing) and lets no other site frame a page (`frame-ancestors 'self'`: a framed /link page can't be clicked through), `Referrer-Policy: same-origin` (proxy URLs carry tokens), `X-Robots-Tag: noindex, nofollow`. And `web/public/robots.txt`: `Disallow: /`. So no inline scripts in `web/index.html` or `web/public`: give them a file. Vite's dev server does not send the policy; the Docker walkthrough does. Styles, pictures and connections are not limited. No HSTS (the proxy's to give).
- **`SubsonicThrottle`** forgets addresses quiet for its minute once it holds more than 1,000 (before, every address stayed).
- **Not done:** escalating per-address bans (fail2ban does it, and the pause covers the account); persisting pauses over restarts; a full CSP.

## Verified (2026-12-03)

Against the API on a scratch data folder, with `X-Forwarded-For` from loopback (a believed proxy) standing in for outside and `X-Forwarded-Proto: https` for HTTPS: setup away from home refused over HTTP, without and with a wrong code, accepted with the logged code typed in lower case with spaces, a common password and the username as password refused; password sign-in over HTTP from outside 403; an administrator's right password from outside 401 with the hint, signed in at home, and from outside once allowed; five wrong passwords from five addresses paused the account (the right one then 429), home and a known-device cookie still signed in, an unknown name paused the same way, Unpause lifted it; codes from outside 403 until allowed; music app failures logged; the headers on `/api/health` and a 404; the log lines above. Headless Chromium: the Sign-in tab (desktop and phone), the Xbox app's sign-in page away from home (opens on the password form, no code button, the HTTPS error), the setup page away from home (the setup code field focused), and at home still opening on a code.
