# Builds DSCollection-<Version>-mods.zip: the mods\ tree of tools\package-beta.ps1 -IncludeMods, without the launcher.
# Reads only the mod source folders; writes only under -Out. Each file is packed once: exact copies elsewhere in the tree
# are listed in mods\dedup.tsv and put back by the installer (restore-dups.ps1) or the launcher (Core/Launch/ModsDedup.cs).
param([string]$Version = '0.9.0-alpha', [string]$Out = 'C:\Modding\scratch\alpha-pkg')
$ErrorActionPreference = 'Stop'
$Stage = Join-Path $Out 'modstage'
$Mods = Join-Path $Stage 'mods'
$Zip = Join-Path $Out "DSCollection-$Version-mods.zip"
$Log = Join-Path $Out 'build-mods.log'
function Log($m) { $l = "$(Get-Date -Format HH:mm:ss) $m"; Write-Host $l; Add-Content -Path $Log -Value $l }
if (Test-Path $Stage) { Remove-Item $Stage -Recurse -Force }
if (Test-Path $Zip) { Move-Item $Zip "$Zip.old" -Force }
function Copy-Tree([string]$from, [string]$to, [string[]]$xd = @(), [string[]]$xf = @()) {
    if (-not (Test-Path $from)) { throw "missing: $from" }
    $a = @($from, $to, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP', '/R:1', '/W:1', '/XD', '.building')
    $a += $xd
    if ($xf.Count) { $a += '/XF'; $a += $xf }
    & robocopy @a | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE): $from" }
    $mb = [math]::Round(((Get-ChildItem $to -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 0)
    Log "$to ($mb MB)"
}
Log "== mods for $Version"
Copy-Tree 'C:\Modding\GearPort\out\dsr' (Join-Path $Mods 'dsr')
Copy-Tree 'C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game' (Join-Path $Mods 'ds2\loader') @() @('dinput8.v*.dll')
Copy-Tree 'C:\Modding\Ds2Collection\pack' (Join-Path $Mods 'ds2\pack')
Copy-Tree 'C:\Modding\BonfireCollection\data\ds3-build\package\bonfire' (Join-Path $Mods 'ds3\1-bonfire') @() @('*.before-*')
Copy-Tree 'C:\Modding\BonfireCollection\data\ds3-build' (Join-Path $Mods 'ds3\2-build') @('package', 'bisect') @('*.before-*')
$b1 = Join-Path $Mods 'ds3\1-bonfire'; $b2 = Join-Path $Mods 'ds3\2-build'; $saved = 0
Get-ChildItem $b2 -Recurse -File | ForEach-Object {
    $rel = $_.FullName.Substring($b2.Length + 1); $twin = Join-Path $b1 $rel
    if ($rel -like '*.before-*\*') { $saved += $_.Length; Remove-Item $_.FullName -Force; return }
    if ((Test-Path $twin) -and (Get-Item $twin).Length -eq $_.Length -and
        (Get-FileHash $twin -Algorithm MD5).Hash -eq (Get-FileHash $_.FullName -Algorithm MD5).Hash) {
        $saved += $_.Length; Remove-Item $_.FullName -Force
    }
}
Get-ChildItem $b2 -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending |
    Where-Object { -not (Get-ChildItem $_.FullName -Force) } | Remove-Item -Force
Log ("ds3\2-build: {0:N0} MB of duplicates and backups dropped" -f ($saved / 1MB))
Copy-Tree 'C:\Modding\BonfireCollection\tools\me3\v0.13.0' (Join-Path $Mods 'me3')
# Exact copies anywhere in mods\ (DS3 _l armor parts, DS2 partslq, ...): keep the first path in ordinal order, list the rest.
$byLength = Get-ChildItem $Mods -Recurse -File | Where-Object { $_.Length -ge 4096 } | Group-Object Length | Where-Object Count -gt 1
$dups = New-Object System.Collections.Generic.List[string]; $dupBytes = 0
foreach ($g in $byLength) {
    $byHash = $g.Group | ForEach-Object { [pscustomobject]@{ F = $_; H = (Get-FileHash $_.FullName -Algorithm SHA256).Hash } } | Group-Object H
    foreach ($h in $byHash) {
        if ($h.Count -lt 2) { continue }
        $files = $h.Group | ForEach-Object { $_.F.FullName.Substring($Mods.Length + 1).Replace('\', '/') } | Sort-Object { $_ } -CaseSensitive
        $keep = $files[0]
        foreach ($copy in $files[1..($files.Count - 1)]) {
            $dups.Add("$copy`t$keep"); $dupBytes += $g.Name
            Remove-Item -LiteralPath (Join-Path $Mods ($copy.Replace('/', '\'))) -Force
        }
    }
}
$manifest = @('# DSCollection mods: each line is a file the pack leaves out and the file it is an exact copy of (paths under mods\).') + ($dups | Sort-Object -CaseSensitive)
[IO.File]::WriteAllText((Join-Path $Mods 'dedup.tsv'), ($manifest -join "`n") + "`n")
Log ("dedup: {0:N0} exact copies ({1:N0} MB) listed in mods\dedup.tsv instead of packed" -f $dups.Count, ($dupBytes / 1MB))
$dll = Get-FileHash (Join-Path $Mods 'ds2\loader\dinput8.dll') -Algorithm MD5
Log "ds2 loader dinput8 md5 $($dll.Hash)"
$sevenZip = @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $sevenZip) { throw '7-Zip not found' }
Log "zipping $Zip"
Push-Location $Stage
& $sevenZip a -tzip -mx=5 -mmt=on $Zip 'mods' | Out-Null
$code = $LASTEXITCODE
Pop-Location
if ($code -ne 0) { throw "7-Zip failed ($code)" }
& $sevenZip t $Zip | Out-Null
if ($LASTEXITCODE -ne 0) { throw "7-Zip test failed ($LASTEXITCODE)" }
$h = (Get-FileHash $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
Log "OK $((Get-Item $Zip).Length) bytes sha256 $h"
Remove-Item $Stage -Recurse -Force
Log 'DONE'
