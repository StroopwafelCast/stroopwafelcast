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
> anyway, give every account a strong password and keep StroopwafelCast up to date.

To open it from anywhere by name, put it behind a reverse proxy that does HTTPS, such as
[Caddy](https://caddyserver.com/), Nginx Proxy Manager or Traefik, on a (sub)domain of its own:
`media.example.com`, not a path like `example.com/media`. With Caddy that's all of it:

```
media.example.com {
	reverse_proxy 192.168.1.10:8097
}
```

Caddy fetches the certificate and passes on what StroopwafelCast needs. With another proxy:

- pass on the `Host` header and `X-Forwarded-For` and `X-Forwarded-Proto` (music apps and radio links use them);
- turn response buffering off for it (Nginx: `proxy_buffering off;`), so films start quickly and a paused one stops
  reading;
- allow uploads of a few MB (Nginx: `client_max_body_size 20m;`) for profile pictures and collection images.

**Which proxies are believed:** StroopwafelCast takes the client's address and HTTPS from proxies on your own network
(private addresses). To narrow that, set `StroopwafelCast__KnownProxies` under `environment:` in `compose.yaml` to a
comma-separated list of addresses and networks, e.g. `- StroopwafelCast__KnownProxies=192.168.1.2,172.16.0.0/12`.

> [!TIP]
> On HTTPS, an Xbox opens StroopwafelCast in its TV layout at once. See [On the TV](on-the-tv.md).

## Watching on a slow connection

The player's **Quality** menu is on **Auto**: it picks a smaller size when the connection needs it. See
[Watching](watching.md#quality).
