# Hosting on a Linux server

How to run the game server and the website on one Linux host (a VPS or a dedicated box), with updates pushed from a
development machine by `tools/deploy/deploy.sh`. The website's tunnel and mail settings are in
[web-hosting.md](web-hosting.md).

## Layout

| Path | Holds | Owner |
|---|---|---|
| `/opt/faolan/game`, `/opt/faolan/web`, `/opt/faolan/cdn` | the published programs (self-contained linux-x64, so no .NET install is needed) | root |
| `/opt/faolan/<target>.prev` | the build before the last deploy, for `rollback` | root |
| `/srv/faolan` | the working directory of all three services: `faolan.json`, `faolan.user.json`, `faolan.db`, `faolan.log`, `terrain/`, `web-keys/`, `cdn-store/`, `backups/` | `faolan` |

All three programs run as the unprivileged system user `faolan`, with `/srv/faolan` the only writable path.

| Unit | Runs |
|---|---|
| `faolan-game.service` | `/opt/faolan/game/Faolan` (all-in-one: login tier and the first realm). A stop sends SIGTERM, which runs the shutdown save. |
| `faolan-web.service` | `/opt/faolan/web/Faolan.Web --contentRoot /opt/faolan/web --urls http://127.0.0.1:7085` in Production |
| `faolan-cdn.service` | `/opt/faolan/cdn/Faolan.Web.Content`, the CDN mirror players' clients fetch game content from, on port 7081 from `./cdn-store` |
| `cloudflared.service` | the named tunnel from `/etc/cloudflared/config.yml`, pointing the site's hostnames at `127.0.0.1:7085` |
| `faolan-backup.timer` | a nightly `sqlite3 .backup` of `faolan.db` into `backups/nightly-<date>.db`, keeping the newest 14 |

`faolan.user.json` on the host sets `Server:ListenAddress` to `0.0.0.0`, `Server:PublicAddress` and the realm's
`IpAddress` to the host's public address, `Mcp:Enabled`, and the `Web` keys (`PublicUrl`, `ForwardedHeaders: true`,
`KeysDir: web-keys`) and `Cdn:PublicAddress` (`http://<host>:7081`). The firewall (ufw) allows SSH, the game ports
7010, 7011, 7014, 7012 and 7001, and the mirror's 7081 only: the website is reached through the tunnel, and MCP stays
on loopback.

## Filling the CDN mirror

The mirror is store-and-forward, so an empty store still works, fetching each blob from Funcom's CDN on first request.
To hold the whole set up front, list an existing store (`<size> <tag>/<path>` lines, gzipped) and let the host fetch it
from Funcom's CDN itself, rather than uploading it:

```sh
sudo systemd-run --unit=faolan-cdn-fill --uid=faolan --gid=faolan \
    python3 <copy-of-cdn-fill.py> <list.gz> /srv/faolan/cdn-store 32
```

The script is `tools/deploy/cdn-fill.py`, copied to the host. It skips files already present at the listed size, checks every resource against the content
md5 its path names (a served blob is raw or `IOz1` + u32 size + zlib, and the hash is of the uncompressed bytes), and
exits non-zero if any file failed, so a rerun picks up where it stopped.

Players' clients reach the mirror only when their PlayFaolan is built with `-p:PlayFaolanCdn=http://<host>:7081`
([play-faolan.md](play-faolan.md)).

## The RDB folder for the 3D viewer

Faolan.Web's model viewer reads the client's RDB folder (`Content:RdbDir`, `/srv/faolan/rdb` on the host). Only its
index files (`le.idx`, `RDBHashIndex.bin`, `RDBDiffIndex.bin`, about 117 MB) need copying from a client install: every
record `le.idx` places in a local `NN.rdbdata` pack is also served by Funcom's CDN at its content hash, so the host
rebuilds the packs itself with `tools/deploy/rdb-rebuild.py`, copied to the host and run as the `faolan` user with the
RDB folder as its argument. A record comes back either identical to the pack's copy or `IOz1`-wrapped where the pack
stores it raw; the script unwraps it to the size `le.idx` states and writes it at its offset, leaving the packs sparse.
It records each written record in `rebuild.done`, so a rerun resumes. The few records whose CDN copy differs from the
install's (the CDN serves another revision, or nothing) are reported as failed; write those from the install's own
packs. On-demand records (file `0xFF`) are never packed: the reader fetches them through the CDN mirror at
`Cdn:PublicAddress`.

## Deploying

```sh
FAOLAN_DEPLOY_HOST=<user>@<host> FAOLAN_DEPLOY_KEY=<ssh-key> tools/deploy/deploy.sh web      # or cdn
FAOLAN_DEPLOY_HOST=<user>@<host> FAOLAN_DEPLOY_KEY=<ssh-key> tools/deploy/deploy.sh game   # --force if players are on
FAOLAN_DEPLOY_HOST=<user>@<host> FAOLAN_DEPLOY_KEY=<ssh-key> tools/deploy/deploy.sh rollback game
```

The script publishes on the development machine, uploads the build beside the running one, swaps it in and restarts
the one service, then checks it is listening. A game deploy refuses while players are connected unless `--force` is
given, and copies `faolan.db` into `backups/` first. A deploy never touches the database or the config; schema
migrations apply when the game server starts, as they do locally.

Run only one tunnel connector per tunnel: two connectors for the same tunnel share its traffic, so moving the site to
the host means stopping the old connector first.
