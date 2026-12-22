<#
.SYNOPSIS
    Makes the public Faolan.Web site and its Cloudflare tunnel start with Windows, before anyone signs in
    (docs/tooling/web-hosting.md). Run it elevated; it installs:

    - the `cloudflared` Windows service, running the named tunnel from the given config file;
    - the `Faolan.Web public` scheduled task, running tools/web/host-public.ps1 -NoPublish at boot as SYSTEM,
      restarted if it stops, with its output in web-host.log at the repo root.

    Publish first (host-public.ps1 without -NoPublish, or dotnet publish to Faolan.Web/bin/public). To publish a new
    build later: Stop-ScheduledTask 'Faolan.Web public', publish, Start-ScheduledTask 'Faolan.Web public'.

.PARAMETER TunnelConfig
    The cloudflared config.yml naming the tunnel and its credentials file (absolute paths).

.PARAMETER Port
    The loopback port the site listens on; must match the tunnel config's ingress.

.PARAMETER Uninstall
    Remove the service and the task instead.
#>
param(
    [string]$TunnelConfig = (Join-Path $env:USERPROFILE '.cloudflared\config.yml'),
    [int]$Port = 7085,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$taskName = 'Faolan.Web public'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$cloudflared = (Get-Command cloudflared -ErrorAction SilentlyContinue).Source
if (-not $cloudflared) { $cloudflared = "${env:ProgramFiles(x86)}\cloudflared\cloudflared.exe" }

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an elevated PowerShell (Run as administrator).'
}

if ($Uninstall) {
    if (Get-Service cloudflared -ErrorAction SilentlyContinue) { & $cloudflared service uninstall 2>&1 | Out-Host }
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host 'Removed the cloudflared service and the site task.'
    return
}

if (-not (Test-Path $TunnelConfig)) { throw "No tunnel config at $TunnelConfig." }
if (-not (Test-Path (Join-Path $repo 'Faolan.Web/bin/public/Faolan.Web.exe'))) { throw 'Publish the site first: tools/web/host-public.ps1.' }

# The tunnel. `service install` registers cloudflared with no arguments, and as LocalSystem it would look for its
# config in the system profile, so the service's command line is pointed at this config explicitly.
# Windows PowerShell turns a native command's stderr into an error record, and cloudflared logs to stderr even when
# it succeeds, so the native calls run with errors not stopping the script and are judged by their exit code.
$ErrorActionPreference = 'Continue'
if (-not (Get-Service cloudflared -ErrorAction SilentlyContinue)) {
    & $cloudflared service install 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "cloudflared service install failed ($LASTEXITCODE)" }
}
Stop-Service cloudflared -ErrorAction SilentlyContinue
$binPath = "`"$cloudflared`" --config `"$TunnelConfig`" tunnel run"
# Written to the registry rather than through `sc.exe config binPath=`: Windows PowerShell mangles the embedded quotes
# on a native command line, and sc rejects the result.
Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\cloudflared' -Name ImagePath -Value $binPath
Set-Service cloudflared -StartupType Automatic
& sc.exe failure cloudflared reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
$ErrorActionPreference = 'Stop'

# The site. SYSTEM at boot, so no one has to sign in; no time limit, and restarted on failure.
$log = Join-Path $repo 'web-host.log'
$script = Join-Path $repo 'tools/web/host-public.ps1'
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -WorkingDirectory $repo `
    -Argument "-NoProfile -ExecutionPolicy Bypass -Command `"& '$script' -Port $Port -NoPublish *> '$log'`""
$trigger = New-ScheduledTaskTrigger -AtStartup
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null

Write-Host "Installed. Start now with: Start-Service cloudflared; Start-ScheduledTask '$taskName'"
