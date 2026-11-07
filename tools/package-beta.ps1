# Builds the Windows beta: dotnet build, Godot export ("Windows Desktop" in src\DSCollection.Launcher\export_presets.cfg),
# then data\, the native DLLs, the notices and a README into out\beta\DSCollection-<version>\, zipped next to it.
#
#   powershell -ExecutionPolicy Bypass -File tools\package-beta.ps1 [-Godot <path to Godot .NET exe>] [-Dotnet <dotnet.exe>]
#
# Needs the Godot 4.7.2 .NET export templates installed (Editor > Manage Export Templates).
[CmdletBinding()]
param(
    [string]$Godot,
    [string]$Dotnet,
    # Copy the Collection mods from the dev folders into mods\ beside the exe (BundledMods' layout). Big.
    [switch]$IncludeMods,
    # The Collection's DS2 content pack (clean, no Echoes content) and the loader set it runs with.
    [string]$Ds2Pack = 'C:\Modding\Ds2Collection\pack',
    [string]$Ds2Loader = 'C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game',
    # Leave the DS2 pack out (it is about 3.4 GB).
    [switch]$SkipDs2Pack
)
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root 'src\DSCollection.Launcher'

# Version from LauncherRoot.CollectionVersion, so the folder name matches what the launcher shows.
$match = Select-String -Path (Join-Path $Project 'UI\LauncherRoot.cs') -Pattern 'CollectionVersion\s*=\s*"([^"]+)"' | Select-Object -First 1
if (-not $match) { throw 'CollectionVersion not found in UI\LauncherRoot.cs' }
$Version = $match.Matches[0].Groups[1].Value

# dotnet: -Dotnet, PATH, then Michael's SDK. Godot finds it through PATH and DOTNET_ROOT.
if (-not $Dotnet) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $Dotnet = $cmd.Source } else { $Dotnet = 'C:\Modding\EchoesOfLordran\workspace\tools\dotnet\dotnet.exe' }
}
if (-not (Test-Path $Dotnet)) { throw "dotnet not found ($Dotnet). Pass -Dotnet." }
$env:DOTNET_ROOT = Split-Path -Parent $Dotnet
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"

# Godot: -Godot, else the .NET editor under C:\Modding\tools\godot-4.7.2-mono (the _console exe waits and shows the log).
if (-not $Godot) {
    $exes = Get-ChildItem 'C:\Modding\tools\godot-4.7.2-mono' -Recurse -Filter 'Godot*mono*.exe' -ErrorAction SilentlyContinue
    $pick = $exes | Where-Object { $_.Name -like '*_console.exe' } | Select-Object -First 1
    if (-not $pick) { $pick = $exes | Select-Object -First 1 }
    if ($pick) { $Godot = $pick.FullName }
}
if (-not $Godot -or -not (Test-Path $Godot)) { throw 'Godot .NET editor not found under C:\Modding\tools\godot-4.7.2-mono. Pass -Godot.' }

$OutRoot = Join-Path $Root 'out\beta'
$Stage = Join-Path $OutRoot "DSCollection-$Version"
$Zip = "$Stage.zip"
if (Test-Path $Stage) { Remove-Item $Stage -Recurse -Force }
if (Test-Path $Zip) { Remove-Item $Zip -Force }
New-Item -ItemType Directory -Path $Stage | Out-Null

Write-Host "== Building $Version with $Dotnet"
& $Dotnet build (Join-Path $Project 'DSCollection.Launcher.csproj') -c ExportRelease
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

Write-Host "== Exporting with $Godot"
$exe = Join-Path $Stage 'DSCollection.exe'
$p = Start-Process -FilePath $Godot -ArgumentList @('--headless', '--path', "`"$Project`"", '--export-release', '"Windows Desktop"', "`"$exe`"") -NoNewWindow -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Godot export failed ($($p.ExitCode))" }
# Godot exits 0 even when the C# part of the export fails, so check the assemblies are there.
$dataDir = Get-ChildItem $Stage -Directory -Filter 'data_DSCollection.Launcher_*' | Select-Object -First 1
if (-not (Test-Path $exe) -or -not $dataDir -or -not (Test-Path (Join-Path $dataDir.FullName 'DSCollection.Launcher.dll'))) {
    throw 'Export incomplete: DSCollection.exe or data_DSCollection.Launcher_*\DSCollection.Launcher.dll missing (see the Godot log above).'
}

Write-Host '== Copying data, native DLLs and notices'
# The export already puts these next to DSCollection.Launcher.dll (csproj CopyToPublishDirectory); a copy next to the
# exe as well means the launcher finds them whichever folder it starts looking from.
Copy-Item (Join-Path $Root 'data') (Join-Path $Stage 'data') -Recurse
foreach ($dev in @('saves', 'ref\michael-code', 'items\standard\tools')) {
    $d = Join-Path $Stage "data\$dev"
    if (Test-Path $d) { Remove-Item $d -Recurse -Force }
}
Get-ChildItem (Join-Path $Stage 'data') -Recurse -Filter '*.md' | Remove-Item -Force
$prebuilt = Join-Path $Root 'native\AutoBoot\prebuilt'
foreach ($f in @('dscboot.dll', 'dscboot-casts.tsv', 'dscboot-spells.tsv', 'dsc-fps-dsr.dll', 'dsc-fps-ds2.dll', 'DSR-FPS-Unlock.ini', 'DS2-FPS-Unlock.ini')) {
    Copy-Item (Join-Path $prebuilt $f) $Stage
}
Copy-Item (Join-Path $Root 'THIRD-PARTY-NOTICES.txt') $Stage
# vgmstream-cli and its DLLs: the launcher decodes each world's menu music from the player's own game with it.
New-Item -ItemType Directory -Path (Join-Path $Stage 'tools\vgmstream') -Force | Out-Null
Copy-Item (Join-Path $Root 'vendor\vgmstream\r2168\*') (Join-Path $Stage 'tools\vgmstream')

@"
Dark Souls Hollowed Collection $Version (beta)
==============================================

One character across Dark Souls Remastered, Dark Souls II: Scholar of the First Sin and Dark Souls III.

Requirements
- Windows 10 or 11, 64-bit.
- Your own Steam copies of the games. No game files ship with this launcher.

Run
- Unzip the whole folder anywhere (keep every file together) and start DSCollection.exe.
- Settings live in %LocalAppData%\DSCollection.

Mods
- Download DSCollection-$Version-mods.zip too and extract it INTO this folder, so a mods folder sits next to
  DSCollection.exe. Without it the launcher still opens, but Cross Mode cannot start.

Beta notes
- Back up your saves before playing:
    DSR: Documents\NBGI\DARK SOULS REMASTERED
    DS2: %AppData%\DarkSoulsII
    DS3: %AppData%\DarkSoulsIII
- Windows may warn about an unrecognised app (the build is unsigned): More info > Run anyway.
- Report problems with what you clicked, which game, and a screenshot.

Licenses: see THIRD-PARTY-NOTICES.txt. Dark Souls is a trademark of FromSoftware / Bandai Namco; this is an
unofficial fan project.
"@ | Set-Content -Path (Join-Path $Stage 'README-BETA.txt') -Encoding UTF8

if ($IncludeMods) {
    Write-Host '== Copying the Collection mods into mods\'
    $Mods = Join-Path $Stage 'mods'
    function Copy-Tree([string]$from, [string]$to, [string[]]$excludeDirs = @()) {
        if (-not (Test-Path $from)) { Write-Warning "missing: $from (skipped)"; return }
        $rcArgs = @($from, $to, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1')
        if ($excludeDirs.Count -gt 0) { $rcArgs += "/XD"; $rcArgs += $excludeDirs }
        & robocopy @rcArgs | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE): $from" }
        $mb = [math]::Round(((Get-ChildItem $to -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 0)
        Write-Host "   $to  ($mb MB)"
    }
    Copy-Tree 'C:\Modding\GearPort\out\dsr' (Join-Path $Mods 'dsr') @('.building')
    Copy-Tree $Ds2Loader (Join-Path $Mods 'ds2\loader')
    if (-not $SkipDs2Pack) { Copy-Tree $Ds2Pack (Join-Path $Mods 'ds2\pack') }
    Copy-Tree 'C:\Modding\BonfireCollection\data\ds3-build\package\bonfire' (Join-Path $Mods 'ds3\1-bonfire')
    Copy-Tree 'C:\Modding\BonfireCollection\data\ds3-build' (Join-Path $Mods 'ds3\2-build') @('package', 'bisect')
    # me3 loads 1-bonfire then 2-build (later wins), so a 2-build file identical to 1-bonfire's at the same path adds
    # nothing: drop it (about 6 GB), along with the patch tools' *.before-* backups.
    $b1 = Join-Path $Mods 'ds3\1-bonfire'; $b2 = Join-Path $Mods 'ds3\2-build'
    $saved = 0
    Get-ChildItem $b2 -Recurse -File | ForEach-Object {
        if ($_.Name -like '*.before-*') { $saved += $_.Length; Remove-Item $_.FullName -Force; return }
        $rel = $_.FullName.Substring($b2.Length + 1)
        $twin = Join-Path $b1 $rel
        if ((Test-Path $twin) -and (Get-Item $twin).Length -eq $_.Length -and
            (Get-FileHash $twin -Algorithm MD5).Hash -eq (Get-FileHash $_.FullName -Algorithm MD5).Hash) {
            $saved += $_.Length; Remove-Item $_.FullName -Force
        }
    }
    Get-ChildItem $b2 -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending |
        Where-Object { -not (Get-ChildItem $_.FullName -Force) } | Remove-Item -Force
    Write-Host ("   ds3\2-build: {0:N0} MB of duplicates and backups dropped" -f ($saved / 1MB))
    Copy-Tree 'C:\Modding\BonfireCollection\tools\me3\v0.13.0' (Join-Path $Mods 'me3')
}

Write-Host "== Zipping $Zip"
$sevenZip = @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($sevenZip) { & $sevenZip a -tzip -mx=5 -mmt=on $Zip $Stage | Out-Null; if ($LASTEXITCODE -ne 0) { throw "7-Zip failed ($LASTEXITCODE)" } }
else { Compress-Archive -Path $Stage -DestinationPath $Zip }   # slow for the mods; install 7-Zip for big builds
$mb = [math]::Round((Get-Item $Zip).Length / 1MB, 1)
Write-Host "Done: $Zip ($mb MB)"
