# Generates assets\app.ico (16/24/32/48/64/256, PNG-compressed) - same speaker glyph as the tray icon.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'assets\app.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function Draw([int]$n) {
    $bmp = New-Object System.Drawing.Bitmap $n, $n
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
    $k = $n / 32.0
    $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(32, 32, 32))
    $g.FillEllipse($bg, 0, 0, $n - 1, $n - 1)
    $blue = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(76, 194, 255))
    $pts = @(@(6,13),@(11,13),@(17,7),@(17,25),@(11,19),@(6,19)) | ForEach-Object { New-Object System.Drawing.PointF ($_[0]*$k), ($_[1]*$k) }
    $g.FillPolygon($blue, [System.Drawing.PointF[]]$pts)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([single](2.2*$k))
    $g.DrawArc($pen, [single](14*$k), [single](11*$k), [single](8*$k), [single](10*$k), -50, 100)
    $g.DrawArc($pen, [single](14*$k), [single](7*$k), [single](13*$k), [single](18*$k), -50, 100)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 256
$images = $sizes | ForEach-Object { ,(Draw $_) }
$fs = [System.IO.File]::Create($out); $w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $b = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Close()
"Wrote $out"
