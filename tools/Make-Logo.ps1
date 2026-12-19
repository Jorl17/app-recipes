# Draw the AppRecipes logo and write engine\logo.ico and docs\logo.png.
# The logo is a recipe card on a blue square: a white card with three lines,
# check marks on the first two lines, and an empty circle on the third.
# Usage: powershell -ExecutionPolicy Bypass -File tools\Make-Logo.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RoundedRectangle([float]$x, [float]$y, [float]$width, [float]$height, [float]$radius) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $width - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $width - $d, $y + $height - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $height - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

# Draw the logo at a size in pixels. All measures are for a 256 pixel logo.
function New-Logo([int]$size) {
    $bitmap = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($size / 256.0, $size / 256.0)

    $blue = [System.Drawing.Color]::FromArgb(255, 15, 108, 189)
    $g.FillPath((New-Object System.Drawing.SolidBrush $blue), (New-RoundedRectangle 8 8 240 240 52))

    $card = New-RoundedRectangle 62 40 132 176 18
    $g.FillPath([System.Drawing.Brushes]::White, $card)

    $line = New-Object System.Drawing.Pen $blue, 14
    $line.StartCap = 'Round'; $line.EndCap = 'Round'
    $check = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 16, 124, 16)), 13
    $check.StartCap = 'Round'; $check.EndCap = 'Round'; $check.LineJoin = 'Round'
    foreach ($y in 84, 128) {
        $g.DrawLines($check, [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF 84, $y), (New-Object System.Drawing.PointF 94, ($y + 10)), (New-Object System.Drawing.PointF 110, ($y - 8))))
        $g.DrawLine($line, 126, $y, 170, $y)
    }
    $open = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 150, 170, 190)), 8
    $g.DrawEllipse($open, 87, 162, 20, 20)
    $g.DrawLine($line, 126, 172, 170, 172)
    $g.Dispose()
    return $bitmap
}

function Get-PngBytes($bitmap) {
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    return $stream.ToArray()
}

# A classic icon image: a 32-bit bitmap stored bottom-up, with a height of
# twice the size, followed by a 1-bit mask that is all zero.
function Get-IconBitmapBytes($bitmap) {
    $size = $bitmap.Width
    $stream = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $stream
    $w.Write([uint32]40); $w.Write([int32]$size); $w.Write([int32]($size * 2))
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]0)
    $w.Write([uint32]0); $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)
    for ($y = $size - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $size; $x++) {
            $c = $bitmap.GetPixel($x, $y)
            $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    $maskRow = [int]([Math]::Ceiling($size / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskRow * $size)))
    return $stream.ToArray()
}

$repository = Split-Path $PSScriptRoot -Parent
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($size in $sizes) {
    if ($size -ge 256) { , (Get-PngBytes (New-Logo $size)) } else { , (Get-IconBitmapBytes (New-Logo $size)) }
}

# An .ico file: a header, one directory entry per size, then the images.
$ico = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $ico
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $side = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$side); $writer.Write([byte]$side); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image, 0, $image.Length) }
[System.IO.File]::WriteAllBytes((Join-Path $repository 'engine\logo.ico'), $ico.ToArray())
[System.IO.File]::WriteAllBytes((Join-Path $repository 'docs\logo.png'), (Get-PngBytes (New-Logo 512)))
"Wrote engine\logo.ico and docs\logo.png"
