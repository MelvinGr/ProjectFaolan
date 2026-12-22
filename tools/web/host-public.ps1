<#
.SYNOPSIS
    Publishes Faolan.Web and runs it the way a public site needs: Release build, Production mode, loopback only,
    ready to sit behind a tunnel or reverse proxy on this machine (docs/tooling/web-hosting.md).

.DESCRIPTION
    A plain `dotnet run` is the Development host: it serves the debug endpoints and, built rather than published,
    the site's CSS only in Development. This script publishes a Release copy and runs that instead, from the repo
    root so faolan.json, faolan.user.json and faolan.db resolve as they do for the server.

    It binds 127.0.0.1 only: the outside world reaches the site through the tunnel or proxy, which terminates HTTPS.
    Web:ForwardedHeaders is switched on so the login throttles see each visitor's address, and Web:KeysDir keeps the
    cookie and reset-link keys in ./web-keys, so a restart signs nobody out.

    Start the game server (Faolan) at least once with the current code first: it applies the database migrations,
    and the site reads columns they add.

.PARAMETER Port
    The loopback port the site listens on; point the tunnel or proxy at http://127.0.0.1:<Port>.

.PARAMETER NoPublish
    Run the last published copy without rebuilding.

.PARAMETER Tunnel
    Also start a Cloudflare quick tunnel (cloudflared must be on PATH) and print its https://*.trycloudflare.com URL.
    Handy for a test; the URL changes on every start, so a lasting site uses a named tunnel instead.
#>
param(
    [int]$Port = 7080,
    [switch]$NoPublish,
    [switch]$Tunnel
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$out = Join-Path $repo 'Faolan.Web/bin/public'

if (-not $NoPublish) {
    dotnet publish (Join-Path $repo 'Faolan.Web/Faolan.Web.csproj') -c Release -o $out
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
}

if ($Tunnel) {
    if (-not (Get-Command cloudflared -ErrorAction SilentlyContinue)) {
        throw 'cloudflared is not on PATH. Install it (winget install --id Cloudflare.cloudflared) or drop -Tunnel.'
    }
    # The quick tunnel prints its URL on stderr; it keeps running in its own window until closed.
    Start-Process cloudflared -ArgumentList @('tunnel', '--url', "http://127.0.0.1:$Port")
    Write-Host 'cloudflared started in its own window: the https://...trycloudflare.com line there is the public URL.'
}

Push-Location $repo
try {
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    # Under a redirect (the startup task's `*> web-host.log`), Windows PowerShell turns the site's stderr lines into
    # error records; with 'Stop' the first one would end the script and the site with it.
    $ErrorActionPreference = 'Continue'
    & (Join-Path $out 'Faolan.Web.exe') --contentRoot $out --urls "http://127.0.0.1:$Port" --Web:ForwardedHeaders true --Web:KeysDir web-keys
}
finally {
    Pop-Location
}
