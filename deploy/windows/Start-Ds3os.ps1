<#
.SYNOPSIS
  Runs a DSCollection ds3os game server natively on Windows (hosting from a home PC).

.DESCRIPTION
  Does what deploy/ds3os/entrypoint.sh does in Docker: writes our settings into ds3os's
  Saved\default\config.json (keeping the rest), starts Server.exe, and copies the server's
  public key to -KeysDir for DSCollection.Server. Run one per game, from the folder holding
  the fork's Server.exe. Steam must be running on this PC.

.EXAMPLE
  .\Start-Ds3os.ps1 -ServerDir C:\DSCollectionHost\ds3os-ds3 -Game Ds3 -Hostname mypc.duckdns.org -InternalKey $env:COLLECTION_INTERNAL_KEY
  .\Start-Ds3os.ps1 -ServerDir C:\DSCollectionHost\ds3os-ds2 -Game Ds2 -Hostname mypc.duckdns.org -InternalKey $env:COLLECTION_INTERNAL_KEY
#>
param(
    [Parameter(Mandatory)] [string] $ServerDir,
    [Parameter(Mandatory)] [ValidateSet('Ds3', 'Ds2')] [string] $Game,
    [Parameter(Mandatory)] [string] $Hostname,
    [Parameter(Mandatory)] [string] $InternalKey,
    [string] $AdmissionUrl = 'http://localhost:8080/internal/ds3os/admission',
    [string] $KeysDir = (Join-Path $PSScriptRoot '..\keys')
)
$ErrorActionPreference = 'Stop'

# Same ports as docker-compose.yml, so the router forwards and the Collection server settings match.
$ports = @{
    Ds3 = @{ GameType = 'DarkSouls3'; Login = 50050; Auth = 50000; GamePort = 50010; Web = 50005 }
    Ds2 = @{ GameType = 'DarkSouls2'; Login = 50150; Auth = 50100; GamePort = 50110; Web = 50105 }
}[$Game]

$saved = Join-Path $ServerDir 'Saved\default'
$configPath = Join-Path $saved 'config.json'
New-Item -ItemType Directory -Force -Path $saved, $KeysDir | Out-Null

$config = if (Test-Path $configPath) { Get-Content $configPath -Raw | ConvertFrom-Json } else { [pscustomobject]@{} }
$settings = [ordered]@{
    GameType               = $ports.GameType
    ServerName             = "DSCollection ($($Game.ToUpper()))"
    ServerDescription      = 'Private DSCollection server.'
    ServerHostname         = $Hostname
    Advertise              = $false
    SupportSharding        = $false
    CollectionAdmissionUrl = $AdmissionUrl
    CollectionAdmissionKey = $InternalKey
    LoginServerPort        = $ports.Login
    AuthServerPort         = $ports.Auth
    GameServerPort         = $ports.GamePort
    WebUIServerPort        = $ports.Web
}
foreach ($name in $settings.Keys) {
    $config | Add-Member -NotePropertyName $name -NotePropertyValue $settings[$name] -Force
}
$config | ConvertTo-Json -Depth 20 | Set-Content -Encoding UTF8 $configPath

$server = Start-Process -FilePath (Join-Path $ServerDir 'Server.exe') -WorkingDirectory $ServerDir -PassThru -NoNewWindow

$publicKey = Join-Path $saved 'public.key'
for ($i = 0; $i -lt 60 -and -not (Test-Path $publicKey) -and -not $server.HasExited; $i++) { Start-Sleep -Seconds 1 }
if (Test-Path $publicKey) {
    Copy-Item $publicKey (Join-Path $KeysDir "$($Game.ToLower()).public.key") -Force
    Write-Host "Published $($Game.ToLower()).public.key to $KeysDir"
}

$server.WaitForExit()
