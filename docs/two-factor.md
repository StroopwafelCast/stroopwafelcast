# Two-factor authentication

- **What** (the user's ask, 2026-12-22): a password sign-in also asks for a code from an authenticator app (TOTP) or a recovery code. **Passkeys are dropped** (the user's call): they need HTTPS and a domain name, and most servers are opened at an IP address.
- **Who must have it** (the user's ask): Administration → **Users** → **Security** has **Not required** (the default), **Administrators only** and **All users** (`SignInSettings.TwoFactor`). When it is not required, each person chooses.
- **When it asks:** at each password sign-in, also at home. The home network fails open behind some proxies ([Sign-in security](sign-in-security.md)), and then a rule for home would turn the second step off without a sign. A session lasts until 30 days unused, so people seldom see the question.

## Codes

- **`Auth/Totp.cs`** is RFC 6238 with SHA-1, 6 digits and 30 seconds, because every authenticator app supports these. The steps before and after the current one also count. The server's clock must be right.
- **A code works once:** `User.TwoFactorStep` holds the last step used, and `TwoFactor.UseAsync` accepts only a newer one, in one SQL statement. The code that turned it on is not counted, so a person can use it to sign in immediately.
- **The secret** is on the user (`ProtectedTwoFactorSecret`), encrypted with `ISecretProtector`, because a check needs it readable. If the DataProtection keys are lost, only the recovery codes work.
- **Recovery codes:** 10 codes of 12 characters (about 59 bits), shown once. `TwoFactorRecoveryCodes` holds only their SHA-256. A used code is deleted.
- **Wrong codes** go to `SignInGuard` under a name of their own (`CodesOf`). Five in 15 minutes pause the codes of that account, also at home, on known devices and for recovery codes. This is stricter than for passwords, because a person who types codes already has the password. Administration → Users → Security shows the pause and the failures (`SignInVia.Code`). The log line is the normal one with `, wrong code` after the place, so the fail2ban filter still matches.

## API

- **`POST /api/auth/login` and `/api/auth/token`** take an optional `code`. Without a code, or with a wrong one, a right password gives 401 with the type `urn:stroopwafelcast:two-factor-code` (429 with the same type while paused). The client then sends the username, the password and the code together, so the server keeps no half sign-in. A person who guesses the password learns that it is right.
- **`/api/auth/me/two-factor`** (`TwoFactorEndpoints`): `GET` the state, `POST /secret` a new secret, `POST` turns it on (password, secret and first code) or moves it to another phone, `POST /recovery-codes` and `POST /off`. Each change needs the password. The server keeps nothing until the first code is right.
- Turning it on or off does not sign other devices out.
- **`DELETE /api/users/{id}/two-factor`:** an administrator turns it off for someone else. For themselves it gives 400, because their own needs the password.

## When it is required

- `TwoFactorSetupMiddleware` gives 403 with the type `urn:stroopwafelcast:two-factor-setup` to a person who must have it and does not. Only endpoints with `AllowBeforeTwoFactor` and anonymous ones work. This also applies to sessions from before the requirement.
- `MeResponse.twoFactorSetup` tells the web app, which opens `/two-factor`. The page asks `/me` every 5 seconds, so a TV goes on when its owner sets it up on a phone.
- The phone app cannot set it up. Its sign-in gives the same 403, with "Set up two-factor authentication in the web app first."
- The first person to sign in with the password of an account without it sets it up. Thus the requirement protects an account only after its owner did this.

## Other ways to sign in

- **Through a provider:** no second step here, also when it is required. The provider asks its own ([Signing in through a provider](sign-in-provider.md)).
- **With a code from a TV:** no second step. The person who approves it is signed in already ([Sign in with a code](sign-in-with-a-code.md)).
- **Music apps:** no second step, because Subsonic has none. Their app password gives only the music API.
- **Administrators away from home:** Administration → Users → Security → Administrators has **From anywhere with two-factor authentication** (`AdminsFromAnywhere` with `AdminsNeedTwoFactor`). An administrator without it gets the answer of a wrong password.

## Locked out

- `StroopwafelCast.Api turn-off-two-factor NAME` turns it off for one person, also while the server runs. It is for an administrator without a phone and recovery codes, and needs access to the server. It finds the data folder as the server does.

## Tests

`TotpTests` (the RFC's codes), `TwoFactorTests` (the API, the requirement, the pause, the command).
