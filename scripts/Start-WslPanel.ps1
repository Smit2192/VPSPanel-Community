param(
    [ValidatePattern('^[A-Za-z0-9._-]+$')]
    [string]$Distribution = 'Ubuntu-24.04'
)

$ErrorActionPreference = 'Stop'

# A foreground Linux process keeps WSL alive after short setup commands exit.
Start-Process -FilePath wsl.exe `
    -ArgumentList @('-d', $Distribution, '-u', 'panel-dev', '--', 'sleep', 'infinity') `
    -WindowStyle Hidden

& wsl.exe -d $Distribution -u root -- systemctl start mssql-server vps-panel-wsl
if ($LASTEXITCODE -ne 0) {
    throw 'Could not start the WSL panel services.'
}

& curl.exe -k --silent --show-error --fail --retry 15 --retry-connrefused `
    --retry-delay 2 --max-time 10 https://localhost:5443/healthz
if ($LASTEXITCODE -ne 0) {
    throw 'Panel health check failed. Check journalctl -u vps-panel-wsl inside WSL.'
}
Write-Host "`nPanel: https://localhost:5443/Login"
