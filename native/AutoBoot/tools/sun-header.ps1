# sun-header.ps1 -In <png> -Out <header>: the launcher icon as a small RGBA array for the start menu plate (entry_plate.cpp).
# Run from native/AutoBoot: -In ....srcDSCollection.Launchericon.png -Out srcentry_sun.h
param([string]$In, [string]$Out, [int]$Size = 64)
Add-Type -AssemblyName System.Drawing
$src = [System.Drawing.Image]::FromFile($In)
$bmp = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
$g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
$g.Clear([System.Drawing.Color]::Transparent)
$g.DrawImage($src, 0, 0, $Size, $Size)
$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("// The launcher's sun (src/DSCollection.Launcher/icon.png), ${Size}x${Size} RGBA, made by tools/sun-header.ps1")
[void]$sb.AppendLine("// (System.Drawing, high-quality bicubic). Straight alpha, one uint32 per pixel: 0xAABBGGRR.")
[void]$sb.AppendLine("#pragma once")
[void]$sb.AppendLine("#include <cstdint>")
[void]$sb.AppendLine("static const int kSunSize = $Size;")
[void]$sb.AppendLine("static const uint32_t kSunPixels[$($Size * $Size)] = {")
for ($y = 0; $y -lt $Size; $y++) {
  $row = @()
  for ($x = 0; $x -lt $Size; $x++) {
    $c = $bmp.GetPixel($x, $y)
    $v = ([uint32]$c.A -shl 24) -bor ([uint32]$c.B -shl 16) -bor ([uint32]$c.G -shl 8) -bor [uint32]$c.R
    $row += ('0x{0:X8}' -f $v)
  }
  [void]$sb.AppendLine('    ' + ($row -join ',') + ',')
}
[void]$sb.AppendLine("};")
[System.IO.File]::WriteAllText($Out, $sb.ToString().Replace("`r`n", "`n").Replace("`n", "`r`n"))
