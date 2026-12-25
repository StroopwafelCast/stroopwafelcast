# Devices and new sign-ins

- **What** (the user's ask, 2026-12-22): each person sees the devices they are signed in on, and signs one out. An administrator signs someone out everywhere, and gets a notice when someone signs in on a new device.
- **What is kept** (the user's choice): the name, the user agent, the last address, the last use, and how it signed in. The record **stays after signing out**, with `EndedAt`. `DeviceCleanupService` removes it one year after its last use (the user's choice). It also goes when its user is removed.

## The server

- **`Device`** is one session: a browser's cookie or a phone app's token. Each sign-in adds one: password, code, first setup and `POST /api/auth/token`. A phone app's `AppSession` has the same id as its device. Music apps (the Subsonic API) have no session, so they are not in the list.
- **`Auth/Devices.cs`** keeps them. The cookie has the id in the claim `stroopwafelcast:device`. `UserSessions` (cookies) and `AppTokenHandler` (tokens) ask `UseAsync` at each request, and a device that is signed out gets 401. So a copy of a cookie also stops when its device signs out.
- **Cached,** because each image and stream request asks. The last use is written at most once an hour, and a new address or user agent at most once a minute. The list shows the cached last use.
- **Sessions from before:** a cookie without the claim gets a device at its next request, so the update signs nobody out. Its id comes from the SHA-256 of the cookie. Many requests at once thus make one device, and the old cookie stops with it. A token from before gets a device in the same way. These have the method `Unknown` and give no notice.
- **A new password** ends all other devices of that person. The device that changed it stays.
- **30 days unused** counts as signed out in the list, because the cookie or token has then expired. `EndedAt` stays empty.

## API

- `GET /api/auth/devices`: the caller's own devices, this one first, then the signed-in ones.
- `DELETE /api/auth/devices/{id}`: signs one of the caller's own devices out. 404 for another person's device, also for an administrator.
- `DELETE /api/users/{id}/devices` (administrators): signs that person out everywhere. For themselves, this device stays. It also changes the security stamp, which ends cookies that have no device yet.
- `GET /api/auth/sign-ins` (administrators): the new sign-ins to show. `POST /api/auth/sign-ins/seen` with their `ids` closes them, and `POST /api/auth/sign-ins/{id}/seen` closes one.

## The notice

- **Which sign-ins** (`SignInSettings.Notices`, Administration → **Users** → **Security**): on a new device from **outside the home network** (`HomeNetworks`, the default), **always**, or **never**. `Devices.AddAsync` decides it at the sign-in (`Device.IsNew`), because the address of a device changes later. Never also hides the notices that are there. When everyone looks home ([Sign-in security](sign-in-security.md), "It fails open"), the default gives no notices.
- **One notice for all of them:** the number of new devices, and the details of the last one. A new sign-in replaces it, and closing it closes all of them.
- **For administrators** (the user's choice), at the top right, in the same way as "A device wants to connect" ([Sign in with a code](sign-in-with-a-code.md)). The web app asks every 5 seconds, but not in the player. Both use `components/auth/use-notices.ts`.
- **New** means that the browser had no known-device cookie for that person ([Sign-in security](sign-in-security.md)). Signing in again on the same browser gives no notice.
- **Not in the browser that did it** (the user's choice): a browser gets no notice of its own sign-in, and none of a device whose code it approved (`Device.ApprovedBy`). The same administrator's other devices do get it.
- A sign-in shows for 7 days, and the list has at most 100. Each administrator closes it for themselves (`SeenSignIn`), and then it is gone on all their devices. An administrator does not hear of sign-ins from before their account.
- The phone app does not show it.

## The web app

- The menu under the person's name → **Account** → **Devices** (`components/account/devices.tsx`). The notice of one's own sign-in opens it there.
- Administration → **Users** → **⋯** → **Sign out everywhere…**, or **Sign out other devices…** on one's own row.
- The walkthrough gives an empty list of sign-ins to its browsers, because the notices cover what it clicks.

Tests: `DevicesTests`.
