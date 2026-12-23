# Signing in through a provider (OpenID Connect)

- **What** (the user's ask, 2026-12-23): people sign in through the OpenID Connect provider of their homelab, such as Authentik. One provider at a time, set in Administration → **Users** → **Authentication provider**.
- **The user's choices:** somebody unknown is refused, and an account is matched by username. Making accounts from the provider's groups comes later as a setting.
- Passwords keep working next to it, so a provider that is down locks nobody with a password out.

## Who gets which account

- `User.OidcIssuer` and `OidcSubject` hold who someone is at the provider: its issuer, and their id there, which never changes. A unique index keeps one person at one account.
- **The first time** (`OidcEndpoints.FindAsync`), an account with the same username is linked. After that only the id counts. Thus someone who is renamed keeps their account, and a new person with an old name does not get it.
- **An administrator is never matched by username.** At some providers people choose their own username or register themselves, and "admin" would take the server over. An administrator links with their password. Anyone can link this way, in one of three places:
  - **The sign-in page,** after the provider's button refused them. The callback keeps who it was in an encrypted cookie for 10 minutes (`GET` and `DELETE /api/auth/provider/pending`). The page names that account, and the password sign-in with `linkProvider` links it. A sign-in without `linkProvider` links nobody and forgets it, because on a shared computer it can be someone else's.
  - **Administration → Users → Authentication provider,** under the form, while one's own account is not linked.
  - **Account → Password.**
- A link to another issuer does not count, so another provider matches again.
- **Accounts without a password:** an administrator leaves the password empty in Add user. `PasswordHash` is empty then, and every password check needs `User.HasPassword`. Such an account cannot be an administrator before it is linked. Its Account window has no Two-factor tab.
- **Unlinking:** one's own in Account, with a password only. An administrator does it for others in Users, which also signs them out.

## The flow

- `Auth/Oidc/OidcClient`: our own client, without a library. Authorization code with PKCE (S256), `state` and `nonce`, the scopes `openid profile`.
- **`POST /api/auth/provider`** gives the address to open, and keeps the attempt in an encrypted cookie (15 minutes, one use). It is a POST with the CSRF header, so another site cannot start a sign-in. `POST /api/auth/me/provider` is the same for linking.
- **`GET /api/auth/provider/callback`** ends it. It opens the page that was asked for (`LocalPage`: only pages of this app), or `/login?provider=` with `not-linked`, `at-home`, `denied`, `expired` or `failed`. Linking comes back with `linked` or `taken`, and finishes only for the person who started it.
- **The redirect URL** is the address in the browser, followed by the callback's path. A server that people open at two addresses needs both at the provider.
- **The ID token** (`IdToken`): RS, PS and ES signatures with the provider's keys, and HS with the client secret. `none` and every other algorithm are refused. Then the issuer, audience, times (2 minutes of skew), nonce and subject.
- The configuration and the keys are kept for an hour. A key id that is not known reads the keys again.
- Requests to the provider do not follow redirects, because the token request has the secret.

## The phone app

The provider's page opens in the phone's browser, and the app gets a token at the end ([The phone app](phone-app.md)). Feature `provider-sign-in`.

1. **`POST /api/auth/provider/app`** gives the app a path to open (`url`) and a `secret`, which the app keeps. The path has a ticket with the hash of the secret, valid for 15 minutes.
2. **`GET /api/auth/provider/app?ticket=…`** opens in the browser and continues to the provider. The browser starts the flow itself, because the callback needs the cookie of the attempt.
3. **The callback** opens `stroopwafelcast://sign-in` with a `code`. The browser itself stays signed out. When something went wrong, `provider` has the same words as for the sign-in page.
4. **`POST /api/auth/provider/token`** exchanges the code and the secret for a token. A code works once, for 2 minutes.

- **Why a secret:** another app on the phone can also claim `stroopwafelcast://` addresses. The code alone is of no use to it.
- **Not linked:** the address has `provider=not-linked`, the person's `name` and a code for 10 minutes. The app asks for a password, and sends the code and the secret with `POST /api/auth/token` (`linkCode`, `linkSecret`), which links the account. The answer is 409 when the code is too old.
- The codes are in memory (`AppSignIns`), so a restart of the server means that someone signs in again.
- The rules for HTTPS and for administrators are checked at the callback and again at the exchange, because the browser and the app can have different addresses.
- The provider needs no second redirect URL when the browser and the app use the same address of the server.

## Rules of this server

- Away from home, it needs HTTPS, as a password does. **Administrators at home only** also counts here.
- **Our two-factor authentication is not asked:** a second step is the provider's to ask. `Device.External` marks the session, and `TwoFactorSetupMiddleware` lets it through. A device that such a session approves with a code gets the mark too. A password sign-in of the same person does not.
- The TV layout has no button for it. A TV signs in with a code.
- When the provider ends an account, sessions here stay until an administrator signs them out.

## Differences between providers

`lib/sign-in-provider.ts` has the presets. They only make the issuer from what an administrator types. The server treats all providers alike, and `CheckAsync` takes the provider's own spelling of its issuer (Authentik's ends with a slash).

| Provider | Issuer | Verified with | What is different |
|---|---|---|---|
| Authentik | `https://host/application/o/<slug>/` | 2026.11.1 | Signs with HS256 when its provider has no signing key. A provider made through its API needs `grant_types: ["authorization_code"]`, or it answers `invalid_request`. |
| Authelia | `https://host` | 4.39.28 | HTTPS only. The username is not in the ID token, so the user info endpoint gives it. |
| Keycloak | `https://host/realms/<realm>` | 26.8.4 | |
| Pocket ID | `https://host` | 3.3.0 | Passkeys instead of passwords. |

A certificate of one's own must be trusted by the server: `SSL_CERT_FILE` on Linux.

## Tests

- `SignInProviderTests` against `Support/FakeProvider` (in memory): matching, linking, forged tokens, settings, accounts without a password, two-factor, away from home, the phone app.
- `sign-in-provider.test.ts`: the presets.
- By hand, 2026-12-23: headless Chromium through the four providers above in Docker, also Authentik without a signing key. Each time: a match, a refusal, an administrator who is not matched, who links, and who signs in. Not tried: a real iPhone, a provider behind a proxy.
- The phone app by hand, 2026-12-23: the Android emulator with Chrome, against Authentik. Tried: a match, a second sign-in, a closed browser, and a refused person who links with a wrong and then the right password. Not tried: the iPhone app.
