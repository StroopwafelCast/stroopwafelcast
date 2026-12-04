# Away from home

StroopwafelCast isn't on the internet by itself: port 8097 is plain HTTP, meant for your own network. To use it away
from home, pick one of these.

## A VPN

The simplest and safest: [Tailscale](https://tailscale.com/), WireGuard or your router's VPN. Your phone joins your
home network and opens the same address as at home. Nothing is open to the internet.

## A reverse proxy with HTTPS

> [!WARNING]
> A VPN is the better choice. A reverse proxy puts StroopwafelCast on the internet, where anyone can reach its sign-in
> page and try passwords, and a security hole in it, once found, can be used against your server. If you open it up
> anyway, give every account a strong password and keep StroopwafelCast up to date. See also
> [What works only at home](#what-works-only-at-home).

To open it from anywhere by name, put it behind a reverse proxy that does HTTPS, such as
[Caddy](https://caddyserver.com/), Nginx Proxy Manager or Traefik, on a (sub)domain of its own:
`media.example.com`, not a path like `example.com/media`. Caddy passes on what StroopwafelCast needs by itself. With
another proxy:

- pass on the `Host` header and `X-Forwarded-For` and `X-Forwarded-Proto` (music apps and radio links use them);
- turn response buffering off for it (Nginx: `proxy_buffering off;`), so films start quickly and a paused one stops
  reading;
- allow uploads of a few MB (Nginx: `client_max_body_size 20m;`) for profile pictures and collection images.

**Which proxies are believed:** StroopwafelCast takes the client's address and HTTPS from proxies on your own network
(private addresses). To narrow that, set `StroopwafelCast__KnownProxies` under `environment:` in `compose.yaml`
([Optional settings](install.md#optional-settings)) to a comma-separated list of addresses and networks, e.g.
`- StroopwafelCast__KnownProxies=192.168.1.2,172.16.0.0/12`.

> [!TIP]
> On HTTPS, an Xbox opens StroopwafelCast in its TV layout at once. See [On the TV](on-the-tv.md).

## What works only at home

Open to the internet, StroopwafelCast keeps a few things for your own network:

- **Setting up:** the first account is made at home. Away from home, setup asks for the **setup code** the server writes
  to its log while it has no account yet (`docker compose logs stroopwafelcast`).
- **Administrators** sign in with their password at home. Signed in there, they stay signed in when they leave.
- **Sign in with a code:** a TV away from home signs in with a password.
- **HTTPS:** away from home, signing in needs HTTPS ("Away from home, sign in over HTTPS.").

Administration → **Sign-in** lets administrators and codes in from anywhere. It also shows **This device** with the
address StroopwafelCast sees: open it on a phone on mobile data. If that says **Your network**, the proxy doesn't pass on
`X-Forwarded-For`, and everyone looks like they're at home.

**Guessed passwords:** after several wrong passwords from outside, that account's password sign-in from outside pauses
for a while, longer each time ("Too many wrong passwords for this account. Try again later."). It never pauses at home,
or on a device that has signed in to that account before, so guessing can't lock you out. Administration → Sign-in
lists paused accounts (with **Unpause**) and the last failed sign-ins.

**Your network** means private addresses (`192.168.…`, `10.…`, `172.16–31.…`) and [Tailscale](https://tailscale.com/).
To change that, set `StroopwafelCast__HomeNetworks` ([Optional settings](install.md#optional-settings)): `none` (no one
is home), or a list such as `private,2a02:a46:1234::/64`.

> [!NOTE]
> At home over IPv6, a device can reach StroopwafelCast from a public IPv6 address and count as away. Open it by its
> IPv4 address at home (`http://192.168.1.10:8097`), or add your IPv6 network to `StroopwafelCast__HomeNetworks`.

## On a server of its own

On a rented server (a VPS) there's no home network. With [Caddy](https://caddyserver.com/) on that server:

1. In `compose.yaml`, let only Caddy reach StroopwafelCast, and tell it no one is home:
   ```yaml
       ports:
         - "127.0.0.1:8097:8097"
       environment:
         - StroopwafelCast__HomeNetworks=none
   ```
2. Install Caddy on the server itself, not in Docker (Docker can hide visitors' addresses), with this `Caddyfile`:
   ```
   media.example.com {
       reverse_proxy 127.0.0.1:8097
   }
   ```
3. `docker compose up -d`, then find the setup code: `docker compose logs stroopwafelcast | grep "setup code"`.
4. Open `https://media.example.com` and create the administrator with that code.
5. Administration → **Sign-in**: set **Administrators** to **From anywhere** (there's no home to sign in from), and give
   them a long password. **This device** should show your own address.
6. Open only ports 22, 80 and 443 in the server's firewall.

## Blocking addresses with fail2ban

Every failed sign-in is logged with the address it came from, as `Sign-in failed for … from 203.0.113.7 (outside)`.
[fail2ban](https://github.com/fail2ban/fail2ban) can block an address that keeps failing. With Docker's log going to the
system journal (in `compose.yaml`, under the service):

```yaml
    logging:
      driver: journald
```

`/etc/fail2ban/filter.d/stroopwafelcast.conf`:

```ini
[Definition]
failregex = StroopwafelCast\.SignIn: (?:Music app s|S)ign-in failed for .* from <HOST> \(outside
            StroopwafelCast\.SignIn: Setup refused from <HOST>:
```

`/etc/fail2ban/jail.d/stroopwafelcast.conf`:

```ini
[stroopwafelcast]
enabled = true
backend = systemd
journalmatch = CONTAINER_NAME=stroopwafelcast
filter = stroopwafelcast
port = http,https
maxretry = 10
findtime = 10m
bantime = 1h
```

This blocks addresses on the computer that runs Caddy, so it works with Caddy on the server itself (as above). Only
failures from outside your network count.

## Watching on a slow connection

The player's **Quality** menu is on **Auto**: it picks a smaller size when the connection needs it. See
[Watching](watching.md#quality).
