#!/usr/bin/env bash
# Deploys the game server and/or the website to a Linux host laid out by docs/tooling/linux-host.md:
# programs in /opt/faolan/{game,web,cdn}, data (faolan.db, config, terrain, web-keys) in /srv/faolan, run by the
# faolan-game, faolan-web and faolan-cdn systemd services.
#
#   FAOLAN_DEPLOY_HOST=user@host tools/deploy/deploy.sh game|web|cdn|both [--force]
#   FAOLAN_DEPLOY_HOST=user@host tools/deploy/deploy.sh rollback game|web|cdn
#
# FAOLAN_DEPLOY_KEY names the SSH private key (optional; otherwise ssh's own defaults apply).
# Each target is published self-contained for linux-x64, so the host needs no .NET install. The previous build is
# kept as /opt/faolan/<target>.prev for `rollback`. A game deploy first copies faolan.db into
# /srv/faolan/backups (the newest 14 are kept) and refuses while players are connected unless --force is given.
# The live database and config are never overwritten by a deploy.
set -euo pipefail

host="${FAOLAN_DEPLOY_HOST:?set FAOLAN_DEPLOY_HOST=user@host}"
ssh_opts=(-o BatchMode=yes)
[[ -n "${FAOLAN_DEPLOY_KEY:-}" ]] && ssh_opts+=(-i "$FAOLAN_DEPLOY_KEY")
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
remote() { ssh "${ssh_opts[@]}" "$host" "$@"; }

service_of() { echo "faolan-$1"; }
project_of() { case $1 in game) echo Faolan ;; web) echo Faolan.Web ;; cdn) echo Faolan.Web.Content ;; esac; }
exe_of() { project_of "$1"; }

check_up() {
    local target=$1 svc; svc=$(service_of "$target")
    sleep 8
    if ! remote "systemctl is-active --quiet $svc"; then
        echo "!! $svc is not running. Last log lines:"; remote "sudo journalctl -u $svc -n 30 --no-pager"; return 1
    fi
    if [[ $target == game ]]; then
        remote "for i in \$(seq 1 30); do ss -ltn | grep -q ':7010 ' && exit 0; sleep 2; done; exit 1" \
            || { echo "!! game server is running but not listening on 7010"; return 1; }
    elif [[ $target == cdn ]]; then
        remote "for i in \$(seq 1 15); do ss -ltn | grep -q ':7081 ' && exit 0; sleep 2; done; exit 1" \
            || { echo "!! CDN mirror is running but not listening on 7081"; return 1; }
    else
        remote "for i in \$(seq 1 15); do curl -fs -o /dev/null http://127.0.0.1:7085/ && exit 0; sleep 2; done; exit 1" \
            || { echo "!! website is running but not answering on 7085"; return 1; }
    fi
    echo "== $svc is up"
}

deploy() {
    local target=$1 force=$2 svc project exe out
    svc=$(service_of "$target"); project=$(project_of "$target"); exe=$(exe_of "$target")

    if [[ $target == game ]]; then
        local players
        players=$(remote "ss -Htn state established '( sport = :7014 )' | wc -l")
        if (( players > 0 )) && [[ $force != yes ]]; then
            echo "!! $players player connection(s) open on the game server. Re-run with --force to restart anyway."
            return 1
        fi
    fi

    out="$(mktemp -d)"
    echo "== publishing $project for linux-x64"
    dotnet publish "$repo/$project/$project.csproj" -c Release -r linux-x64 --self-contained true \
        -p:DebugType=none -o "$out" -v q -nologo
    echo "== uploading"
    remote "sudo rm -rf /opt/faolan/$target.new && sudo mkdir -p /opt/faolan/$target.new"
    # Only createdump may be missing; any other failure (the remote tar on a full disk) stops the deploy here.
    tar -C "$out" -czf - . | remote "set -e; sudo tar -C /opt/faolan/$target.new -xzf -; \
        sudo chmod 755 /opt/faolan/$target.new/$exe; \
        if [ -e /opt/faolan/$target.new/createdump ]; then sudo chmod 755 /opt/faolan/$target.new/createdump; fi; \
        sudo chown -R root:root /opt/faolan/$target.new"
    rm -rf "$out"

    if [[ $target == game ]]; then
        echo "== backing up faolan.db"
        # /srv/faolan is private to the faolan user (0750), so the whole backup runs as that user.
        remote "sudo -u faolan sh -c 'cd /srv/faolan && sqlite3 faolan.db \".backup backups/faolan-\$(date -u +%Y%m%d-%H%M%S).db\" \
            && ls -1t backups/faolan-*.db | tail -n +15 | xargs -r rm -f'"
    fi

    echo "== restarting $svc"
    remote "sudo systemctl stop $svc \
        && sudo rm -rf /opt/faolan/$target.prev \
        && sudo mv /opt/faolan/$target /opt/faolan/$target.prev \
        && sudo mv /opt/faolan/$target.new /opt/faolan/$target \
        && sudo systemctl start $svc"
    check_up "$target"
}

rollback() {
    local target=$1 svc; svc=$(service_of "$target")
    remote "test -d /opt/faolan/$target.prev" || { echo "!! no previous $target build to roll back to"; return 1; }
    echo "== rolling $svc back to the previous build"
    remote "sudo systemctl stop $svc \
        && sudo mv /opt/faolan/$target /opt/faolan/$target.bad \
        && sudo mv /opt/faolan/$target.prev /opt/faolan/$target \
        && sudo mv /opt/faolan/$target.bad /opt/faolan/$target.prev \
        && sudo systemctl start $svc"
    check_up "$target"
}

force=no
args=()
for a in "$@"; do [[ $a == --force ]] && force=yes || args+=("$a"); done
case "${args[0]:-}" in
    game|web|cdn) deploy "${args[0]}" "$force" ;;
    # Two plain calls, never `a && b`: bash turns set -e off inside a function called left of &&.
    both)
        deploy game "$force"
        deploy web "$force"
        ;;
    rollback) [[ ${args[1]:-} =~ ^(game|web|cdn)$ ]] || { echo "usage: $0 rollback game|web|cdn"; exit 2; }
              rollback "${args[1]}" ;;
    *) echo "usage: $0 game|web|cdn|both [--force]  |  $0 rollback game|web|cdn"; exit 2 ;;
esac
