# Away from home

StroopwafelCast isn't on the internet by itself: port 8097 is plain HTTP, meant for your own network. To use it away
from home, pick one of these.

## A VPN

The simplest and safest: [Tailscale](https://tailscale.com/), WireGuard or your router's VPN. Your phone joins your
home network and opens the same address as at home. Nothing is open to the internet.

## A reverse proxy with HTTPS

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

The player's **Quality** menu is on **Auto**: it measures the connection and picks a smaller size when the film
doesn't fit through it, and goes back up when it does. See [Watching](watching.md#quality).
