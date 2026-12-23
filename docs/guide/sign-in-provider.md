# Sign in with Authentik and others

Do you use Authentik, Authelia, Keycloak or Pocket ID for your other apps? Then people can use the same account for
StroopwafelCast. Other providers that support OpenID Connect work too.

## Set it up

1. In StroopwafelCast, go to Administration → **Users** → **Authentication provider** and choose your provider.
2. Copy the **Redirect URL**.
3. At your provider, make a new client (see below) and paste the redirect URL there.
4. Copy the client ID and the client secret to StroopwafelCast.
5. Fill in the address of your provider and select **Save**.

The sign-in page now has a button for your provider.

> [!IMPORTANT]
> Do you open StroopwafelCast at more than one address, for example at home and away? Then add a redirect URL for each
> address at your provider.

### Authentik

1. Go to **Applications** and create an application with a provider.
2. Choose **OAuth2/OpenID Provider** and paste the redirect URL.
3. In StroopwafelCast, type the slug of the application under **Application slug**.

### Authelia

Add a client to `identity_providers.oidc.clients` in your configuration. Put your own redirect URL and the hash of your
secret in it:

```yaml
- client_id: stroopwafelcast
  client_name: StroopwafelCast
  client_secret: '$pbkdf2-sha512$…'
  authorization_policy: one_factor
  require_pkce: true
  pkce_challenge_method: S256
  redirect_uris:
    - https://films.example.com/api/auth/provider/callback
  scopes: [openid, profile]
```

### Keycloak

1. In your realm, create a client of the type **OpenID Connect**.
2. Turn on **Client authentication** and paste the redirect URL under **Valid redirect URIs**. The secret is in the tab
   **Credentials**.
3. In StroopwafelCast, type the name of your realm under **Realm**.

### Pocket ID

Add an OIDC client in the administration of Pocket ID and paste the redirect URL as the callback URL.

## Add people

Add each person in Administration → **Users**, with **the same username** as at your provider. Leave the password empty.
The first time they sign in with the button, their accounts are linked. People who have no account here can't come in.

Did they already have an account here with the same username? Then it is linked at their first sign-in, and they keep
their watch history.

## Administrators

An administrator links their account themselves, once. Right after you save the provider, select **Link…** next to
**Your account** and type your password.

Did you skip that? Then use the button of your provider on the sign-in page. It asks for your StroopwafelCast username
and password once, and links the accounts. This also works for people with another username at your provider. You can
also link in **Account** → **Password**.

Keep your password. You need it when your provider doesn't work.

## Good to know

- **Two-factor authentication:** your provider asks for it. StroopwafelCast doesn't ask a second time.
- **On a TV:** sign in with a code from your phone or computer.
- **In the phone app:** use the same button on its sign-in page. The app needs version 0.1.3 or later.
- **Music apps** use their own password, as before.
- When you remove someone at your provider, also remove them in StroopwafelCast.
