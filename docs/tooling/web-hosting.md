# Hosting Faolan.Web on a public URL

`Faolan.Web` (the armory, the character viewer, account registration and the GM tools) runs on this machine and is
reached from the internet through a tunnel or reverse proxy that terminates HTTPS. The site itself listens on
loopback only, so nothing but the tunnel or proxy can reach it directly.

## Running the site for the public

`tools/web/host-public.ps1` publishes a Release copy and runs it from the repo root:

```powershell
powershell -ExecutionPolicy Bypass -File tools/web/host-public.ps1            # http://127.0.0.1:7080, for the tunnel or proxy to point at
powershell -ExecutionPolicy Bypass -File tools/web/host-public.ps1 -Port 7085 # another loopback port
powershell -ExecutionPolicy Bypass -File tools/web/host-public.ps1 -Tunnel    # also start a Cloudflare quick tunnel (a temporary URL)
```

It differs from `dotnet run --project Faolan.Web` in what a public site needs:

- **Production mode.** The Development host also maps the `/api/debug/...` endpoints, which return raw client
  assets to anyone. A built (not published) copy serves its CSS only in Development, so the script publishes.
- **`Web:ForwardedHeaders` on.** Behind a tunnel every connection comes from loopback, so without it the login and
  registration throttles count every visitor as one address. Only loopback proxies are believed, so a visitor cannot
  forge an address by sending the header themselves.
- **`Web:KeysDir` set to `./web-keys`** (gitignored). The keys there sign the sign-in cookie and the reset links;
  kept on disk, a restart signs nobody out. They are secrets: never commit or share them.

The game server applies database migrations at startup. Start it once with the current code before the site, or
the site fails on a column the migration adds.

## Starting with Windows

`tools/web/install-startup.ps1`, run from an elevated PowerShell after a first publish, keeps the site up without
anyone signed in: it installs the `cloudflared` Windows service (pointed at the tunnel's `config.yml`) and a
`Faolan.Web public` scheduled task that runs `host-public.ps1 -NoPublish` as SYSTEM at boot, restarting it if it
stops. The site's output goes to `web-host.log` at the repo root. The running site locks its published copy, so a new
build is `Stop-ScheduledTask 'Faolan.Web public'`, a publish, then `Start-ScheduledTask 'Faolan.Web public'`.
`-Uninstall` removes both.

## Getting a URL

**Cloudflare Tunnel** needs no open router port and no certificate work, and it hides the home address:

- A **quick tunnel** (`-Tunnel`, or `cloudflared tunnel --url http://127.0.0.1:7080`) needs no account and prints an
  `https://<random>.trycloudflare.com` URL. The URL changes on every start, so it suits a test.
- A **named tunnel** gives a lasting address on a domain you own, managed in Cloudflare (a cheap domain is enough).
  Create it in the Cloudflare dashboard (Zero Trust, Networks, Tunnels), add a public hostname such as
  `faolan.<your-domain>` pointing at `http://127.0.0.1:7080`, and install the connector it offers as a Windows
  service, so it starts with the machine.

**A reverse proxy** such as Caddy works too: forward TCP 80 and 443 on the router to this machine, point a DNS name
(a dynamic-DNS name is fine) at the public address, and proxy that name to `127.0.0.1:7080`. Caddy obtains the HTTPS
certificate itself.

Set `Web:PublicUrl` in `faolan.user.json` to the final address (`https://faolan.<your-domain>`). Reset mail links
there and nowhere else: without it no reset mail is sent, because a link built from the request would follow its `Host`
header, which whoever sends the request chooses.

## Password resets

An account may carry an email address, given at `/register` or changed on `/account` (behind the current password,
since whoever holds the address can take over the account). `/forgot` takes a user name or an address and mails a
link to every account it names that has an address; the answer is the same whether or not one matched. A link works
for one hour and once: it is signed with the account's current password stamp, so the reset spends it, and it
needs no table (`PasswordResetService`). The sign-in cookie carries the same stamp, so a password change or reset
signs out every other session of the account within a minute; the session that changed it stays signed in.

Mail goes out through the `Smtp` settings, set in `faolan.user.json` (the password never in `faolan.json`):

```json
{
	"Smtp": { "Host": "smtp.example.org", "Port": 587, "UserName": "faolan@example.org", "Password": "...", "From": "faolan@example.org" },
	"Web": { "PublicUrl": "https://faolan.example.org" }
}
```

Any SMTP submission service works on port 587 with STARTTLS (implicit TLS on 465 is not supported). A Gmail account
needs an app password. Without `Smtp:Host` and `Web:PublicUrl` the site sends no mail (it logs a warning at startup
when only the first is set) and `/forgot` says to ask staff: a staff member opens the account under `/admin` and
presses **Password reset link**, which shows a link to hand over by other means. An Administrator can make one for any
account; a GameMaster only for a player account (not staff, no GM mask), since a link for a higher account would let
them sign in as it.

A signed-in player changes their password or address on `/account`. Both forms ask for the current password, and a
wrong one counts against the same throttle as a failed sign-in. The game reads the same password column, so the new
password works in game at the next login.

## Players connecting to the game

The site's URL does not make the game server reachable. Players also need the server's address (`Server:PublicAddress`
and each realm's `IpAddress`), the game ports open, and a client patched for this server (`Faolan.ClientLauncher --patch-login` when `Server:PrivateKey` is set).
