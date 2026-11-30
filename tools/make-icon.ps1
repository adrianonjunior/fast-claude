# Generates assets/app.ico: orange circle with a white spark (original artwork for this project).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path (Split-Path $MyInvocation.MyCommand.Path)
$out = Join-Path $root 'assets\app.ico'

function New-IconPng([int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([Drawing.Color]::Transparent)
    $accent = [Drawing.Color]::FromArgb(217, 119, 87)
    $b = New-Object Drawing.SolidBrush $accent
    $g.FillEllipse($b, 0.5, 0.5, $size - 1, $size - 1)
    $c = $size / 2.0; $r = $size * 0.33
    $pen = New-Object Drawing.Pen ([Drawing.Color]::White), ([Math]::Max(1.6, $size * 0.085))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    for ($i = 0; $i -lt 8; $i++) {
        $a = $i * [Math]::PI / 4
        $len = if ($i % 2 -eq 0) { $r } else { $r * 0.68 }
        $in = $r * 0.16
        $g.DrawLine($pen, [float]($c + [Math]::Cos($a) * $in), [float]($c + [Math]::Sin($a) * $in), [float]($c + [Math]::Cos($a) * $len), [float]($c + [Math]::Sin($a) * $len))
    }
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 256
$pngs = @(); foreach ($s in $sizes) { $pngs += ,(New-IconPng $s) }
$fs = [IO.File]::Create($out)
$w = New-Object IO.BinaryWriter $fs
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $pngs[$i]
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$d.Length); $w.Write([UInt32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $w.Write($d) }
$w.Close()
[IO.File]::WriteAllBytes((Join-Path $root 'assets\icon.png'), $pngs[$pngs.Count - 1])
"icon: $out"
