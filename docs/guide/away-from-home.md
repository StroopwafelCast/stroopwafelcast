# Away from home

By default, you cannot open StroopwafelCast from the internet. Port 8097 uses plain HTTP, which is only for your own
network. To use StroopwafelCast away from home, choose one of these methods.

## A VPN

A VPN is the simplest and safest method. Use [Tailscale](https://tailscale.com/), WireGuard or the VPN of your router.
Your phone connects to your home network and opens the same address as at home. Nothing is open to the internet.

## A reverse proxy with HTTPS

> [!WARNING]
> A VPN is the better choice. A reverse proxy puts StroopwafelCast on the internet. Anyone can then open the sign-in page
> and try passwords. An attacker can also use a security problem in StroopwafelCast against your server. If you use a
> reverse proxy, give every account a strong password and keep StroopwafelCast up to date. See also
> [What works only at home](#what-works-only-at-home).

A reverse proxy lets you open StroopwafelCast by name from any location. Use a proxy that supports HTTPS, such as
[Caddy](https://caddyserver.com/), Nginx Proxy Manager or Traefik. Give StroopwafelCast its own domain or subdomain, such
as `media.example.com`. Do not use a path such as `example.com/media`.

Caddy needs no more settings. For another proxy, do these steps:

- Pass on the `Host` header, `X-Forwarded-For` and `X-Forwarded-Proto`. Music apps and radio links use them.
- Turn off response buffering (Nginx: `proxy_buffering off;`). Movies then start quickly, and a paused movie stops
  reading.
- Allow uploads of a few MB (Nginx: `client_max_body_size 20m;`) for profile pictures and collection images.

**Trusted proxies:** StroopwafelCast accepts the client address and HTTPS from proxies on your own network (private
addresses). To trust fewer proxies, set `StroopwafelCast__KnownProxies` under `environment:` in `compose.yaml`
([Optional settings](install.md#optional-settings)). Use a list of addresses and networks with commas between them, e.g.
`- StroopwafelCast__KnownProxies=192.168.1.2,172.16.0.0/12`.

> [!TIP]
> On HTTPS, an Xbox opens StroopwafelCast in its TV layout immediately. See [On the TV](on-the-tv.md).

## What works only at home

When StroopwafelCast is open to the internet, some functions work only on your own network:

- **Setup:** create the first account at home. Away from home, setup asks for the **setup code**. The server writes this
  code to its log while it has no account (`docker compose logs stroopwafelcast`).
- **Administrators:** administrators sign in with their password at home. They then stay signed in when they leave.
- **Sign in with a code:** this works only at home. A TV away from home signs in with a password.
- **HTTPS:** away from home, you must use HTTPS to sign in ("Away from home, sign in over HTTPS.").

In Administration → **Users** → **Security**, you can allow administrators and codes from anywhere. For administrators, the safest
choice is **From anywhere with two-factor authentication**
([Two-factor authentication](users.md#two-factor-authentication)). The page also shows **This
device** with the address that StroopwafelCast sees. To do a test of your proxy, open the page on a phone that uses
mobile data. If the page says **Your network**, the proxy does not pass on `X-Forwarded-For`. StroopwafelCast then
treats everyone as if they are at home.

**Guessed passwords:** after several wrong passwords from outside, StroopwafelCast pauses password sign-in from outside
for that account. The message is "Too many wrong passwords for this account. Try again later." Each pause is longer than
the one before it. There is no pause at home, or on a device that signed in to that account before. Thus, another person
cannot lock you out. Administration → **Users** → **Failed sign-ins** shows the paused accounts (with **Unpause**) and
the last failed sign-ins.

**Your network** means private addresses (`192.168.…`, `10.…`, `172.16–31.…`) and [Tailscale](https://tailscale.com/).
To change this, set `StroopwafelCast__HomeNetworks` ([Optional settings](install.md#optional-settings)). Use `none` if
no address is at home, or use a list such as `private,2a02:a46:1234::/64`.

> [!NOTE]
> At home, a device can connect to StroopwafelCast from a public IPv6 address. StroopwafelCast then treats the device as
> away from home. To prevent this, open StroopwafelCast by its IPv4 address (`http://192.168.1.10:8097`). You can also
> add your IPv6 network to `StroopwafelCast__HomeNetworks`.

## On a server of its own

A rented server (a VPS) has no home network. Use [Caddy](https://caddyserver.com/) on that server:

1. In `compose.yaml`, let only Caddy connect to StroopwafelCast, and set the home network to `none`:
   ```yaml
       ports:
         - "127.0.0.1:8097:8097"
       environment:
         - StroopwafelCast__HomeNetworks=none
   ```
2. Install Caddy on the server itself, not in Docker, because Docker can hide the addresses of visitors. Use this
   `Caddyfile`:
   ```
   media.example.com {
       reverse_proxy 127.0.0.1:8097
   }
   ```
3. Run `docker compose up -d`.
4. Find the setup code: `docker compose logs stroopwafelcast | grep "setup code"`.
5. Open `https://media.example.com` and create the administrator with that code.
6. Turn on [two-factor authentication](users.md#two-factor-authentication) for your account. Then go to Administration →
   **Sign-in** and set **Administrators** to **From anywhere with two-factor authentication**. This is necessary because
   this server has no home network.
   Make sure that **This device** shows your own address.
7. Give the administrators a long password.
8. In the firewall of the server, open only ports 22, 80 and 443.

## Blocking addresses with fail2ban

StroopwafelCast logs every failed sign-in with its address, as `Sign-in failed for … from 203.0.113.7 (outside)`.
[fail2ban](https://github.com/fail2ban/fail2ban) can block an address after many failed sign-ins.

First, send the Docker log to the system journal. Add this to `compose.yaml`, under the service:

```yaml
    logging:
      driver: journald
```

Then create `/etc/fail2ban/filter.d/stroopwafelcast.conf`:

```ini
[Definition]
failregex = StroopwafelCast\.SignIn: (?:Music app s|S)ign-in failed for .* from <HOST> \(outside
            StroopwafelCast\.SignIn: Setup refused from <HOST>:
```

Also create `/etc/fail2ban/jail.d/stroopwafelcast.conf`:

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

fail2ban blocks addresses on the computer that runs Caddy. Thus, Caddy must run on the server itself, as in the steps
above. fail2ban counts only failed sign-ins from outside your network.

## Watching on a slow connection

The default in the **Quality** menu of the player is **Auto**. It selects a smaller size when the connection is slow. See
[Watching](watching.md#quality).
