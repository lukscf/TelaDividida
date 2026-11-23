# Gera tela.ico (16/32/48/256) — TV com divisão 70/30, azul e verde.
Add-Type -AssemblyName System.Drawing
$out = Join-Path (Split-Path $PSScriptRoot) 'tela.ico'
$sizes = 16, 32, 48, 256
$pngs = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $pad = [Math]::Max(1, [int]($s * 0.06))
    $tvH = [int](($s - 2 * $pad) * 0.70)
    $tv = New-Object System.Drawing.Rectangle $pad, ([int](($s - $tvH) / 2) - [int]($s * 0.04)), ($s - 2 * $pad), $tvH
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(20, 22, 28))), $tv)
    $b = [Math]::Max(1, [int]($s * 0.05))
    $inner = New-Object System.Drawing.Rectangle ($tv.X + $b), ($tv.Y + $b), ($tv.Width - 2 * $b), ($tv.Height - 2 * $b)
    $lw = [int]($inner.Width * 0.7)
    $gap = [Math]::Max(1, [int]($s * 0.03))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(64, 132, 255))), $inner.X, $inner.Y, ($lw - $gap), $inner.Height)
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(56, 200, 120))), ($inner.X + $lw), $inner.Y, ($inner.Width - $lw), $inner.Height)
    $standW = [int]($s * 0.36); $standH = [Math]::Max(1, [int]($s * 0.06))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(120, 126, 140))), [int](($s - $standW) / 2), ($tv.Bottom + [int]($s * 0.06)), $standW, $standH)
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    , $ms.ToArray()
}
$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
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
"ok: $out"
