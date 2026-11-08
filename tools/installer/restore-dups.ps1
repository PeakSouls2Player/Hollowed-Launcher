# Puts back the duplicate files the mods pack ships only once (mods\dedup.tsv: "<copy>`t<source>", paths under mods\).
# Run by the installer right after it extracts the pack; the launcher does the same for a pack extracted by hand
# (Core/Launch/ModsDedup.cs) and both write mods\dedup.done (the manifest's SHA-256) when every copy is in place.
param([Parameter(Mandatory)][string]$Mods)
$ErrorActionPreference = 'Stop'
$manifest = Join-Path $Mods 'dedup.tsv'
if (-not (Test-Path -LiteralPath $manifest)) { exit 0 }
$root = [IO.Path]::GetFullPath($Mods).TrimEnd('\') + '\'
$n = 0
foreach ($line in [IO.File]::ReadAllLines($manifest)) {
    if ($line.Length -eq 0 -or $line.StartsWith('#')) { continue }
    $parts = $line.Split("`t")
    if ($parts.Count -ne 2) { throw "dedup.tsv: bad line '$line'" }
    $copy = [IO.Path]::GetFullPath((Join-Path $Mods ($parts[0] -replace '/', '\')))
    $source = [IO.Path]::GetFullPath((Join-Path $Mods ($parts[1] -replace '/', '\')))
    if (-not $copy.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -or
        -not $source.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw "dedup.tsv: '$line' leaves the mods folder" }
    if ([IO.File]::Exists($copy)) { continue }
    if (-not [IO.File]::Exists($source)) { throw "dedup.tsv: $($parts[1]) is missing" }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($copy))
    [IO.File]::Copy($source, "$copy.dedup-tmp", $true)
    [IO.File]::Move("$copy.dedup-tmp", $copy)
    $n++
}
$hash = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($manifest))).Replace('-', '')
[IO.File]::WriteAllText((Join-Path $Mods 'dedup.done'), $hash)
Write-Output "Put back $n duplicate file(s)."
