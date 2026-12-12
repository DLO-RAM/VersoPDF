# Draws the application icon (F16) and writes app.ico: 8 PNG images (16 to 256 px, 32-bit with alpha).
# Original generic drawing: white page with a folded corner, two grey lines, a blue band with "PDF" in white from 32 px.
# Run only when the drawing changes (the result depends on GDI+ and Segoe UI): powershell -NoProfile -File make-icon.ps1
param([string]$Out = (Join-Path $PSScriptRoot 'app.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Point([double]$X, [double]$Y) {
    New-Object System.Drawing.PointF ([single]$X), ([single]$Y)
}

function New-Color([int]$R, [int]$G, [int]$B) {
    [System.Drawing.Color]::FromArgb(255, $R, $G, $B)
}

# One image of $Size pixels, as PNG bytes. Coordinates are in 1/32 of the icon.
function New-Frame([int]$Size) {
    $bmp = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $Size / 32.0
    $left = 5 * $u
    $top = 1.5 * $u
    $right = 27 * $u
    $bottom = 30.5 * $u
    $fold = 7 * $u

    $page = New-Object System.Drawing.Drawing2D.GraphicsPath
    $page.AddPolygon([System.Drawing.PointF[]]@(
        (New-Point $left $top),
        (New-Point ($right - $fold) $top),
        (New-Point $right ($top + $fold)),
        (New-Point $right $bottom),
        (New-Point $left $bottom)))
    $g.FillPath([System.Drawing.Brushes]::White, $page)
    $border = New-Object System.Drawing.Pen (New-Color 110 118 128), ([Math]::Max(1.0, $u))
    $g.DrawPath($border, $page)

    $corner = New-Object System.Drawing.Drawing2D.GraphicsPath
    $corner.AddPolygon([System.Drawing.PointF[]]@(
        (New-Point ($right - $fold) $top),
        (New-Point ($right - $fold) ($top + $fold)),
        (New-Point $right ($top + $fold))))
    $g.FillPath((New-Object System.Drawing.SolidBrush (New-Color 205 211 219)), $corner)
    $g.DrawPath($border, $corner)

    $lines = New-Object System.Drawing.Pen (New-Color 170 178 189), ([Math]::Max(1.0, 1.2 * $u))
    foreach ($y in 9, 12.5) {
        $g.DrawLine($lines, 8.5 * $u, $y * $u, 20 * $u, $y * $u)
    }

    $band = New-Object System.Drawing.RectangleF (2 * $u), (17 * $u), (26 * $u), (10 * $u)
    $g.FillRectangle((New-Object System.Drawing.SolidBrush (New-Color 31 87 158)), $band)
    if ($Size -ge 32) {
        $text = New-Object System.Drawing.Drawing2D.GraphicsPath
        $format = New-Object System.Drawing.StringFormat
        $format.Alignment = 'Center'
        $format.LineAlignment = 'Center'
        $font = New-Object System.Drawing.FontFamily 'Segoe UI'
        $text.AddString('PDF', $font, [int][System.Drawing.FontStyle]::Bold, 8.6 * $u, $band, $format)
        $g.FillPath([System.Drawing.Brushes]::White, $text)
    }
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$frames = foreach ($s in $sizes) {
    , (New-Frame $s)
}

$fs = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $fs
try {
    # ICONDIR: reserved, type 1 (icon), image count.
    $w.Write([uint16]0)
    $w.Write([uint16]1)
    $w.Write([uint16]$sizes.Count)
    # ICONDIRENTRY per image (a size of 256 is written as 0), then the PNG data.
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
        $w.Write([byte]$d)
        $w.Write([byte]$d)
        $w.Write([byte]0)
        $w.Write([byte]0)
        $w.Write([uint16]1)
        $w.Write([uint16]32)
        $w.Write([uint32]$frames[$i].Length)
        $w.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($f in $frames) {
        $w.Write($f)
    }
}
finally {
    $w.Dispose()
}
Write-Host "Wrote $Out ($((Get-Item -LiteralPath $Out).Length) bytes)"
