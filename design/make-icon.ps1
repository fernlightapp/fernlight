# Draws app\Fernlight.ico: a fern shaped like an F, with a small light.
# Run: powershell -STA -ExecutionPolicy Bypass -File design\make-icon.ps1
param([string]$Out = "$PSScriptRoot\..\app\Fernlight.ico")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

function New-Color($hex) { (New-Object Windows.Media.BrushConverter).ConvertFromString($hex) }

function New-Picture([int]$size) {
    # Drawn on a 256 x 256 square. Small sizes get bolder lines and a bigger light, so they stay clear.
    $small = $size -le 24
    $width = if ($small) { 34 } else { 28 }
    $light = if ($small) { 27 } else { 22 }
    $pen = New-Object Windows.Media.Pen (New-Color '#BFE8B4'), $width
    $pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'; $pen.LineJoin = 'Round'
    $visual = New-Object Windows.Media.DrawingVisual
    $c = $visual.RenderOpen()
    $c.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))
    $c.DrawRoundedRectangle((New-Color '#0F3F38'), $null, (New-Object Windows.Rect 0, 0, 256, 256), 58, 58)
    foreach ($path in 'M 84,208 L 84,120 Q 84,58 146,58 L 184,58', 'M 84,184 Q 84,134 134,134') {
        $c.DrawGeometry($null, $pen, [Windows.Media.Geometry]::Parse($path))
    }
    $c.DrawEllipse((New-Color '#FFC67A'), $null, (New-Object Windows.Point 186, 134), $light, $light)
    $c.Close()
    $picture = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $picture.Render($visual)
    $picture
}

function Get-Bytes($picture, [int]$size) {
    $stream = New-Object IO.MemoryStream
    if ($size -eq 256) {
        $png = New-Object Windows.Media.Imaging.PngBitmapEncoder
        $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($picture))
        $png.Save($stream)
        return , $stream.ToArray()
    }
    # A bitmap without its file header, bottom row first, then an empty mask.
    $straight = New-Object Windows.Media.Imaging.FormatConvertedBitmap $picture, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
    $row = $size * 4
    $pixels = New-Object byte[] ($row * $size)
    $straight.CopyPixels($pixels, $row, 0)
    $w = New-Object IO.BinaryWriter $stream
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2)); $w.Write([int16]1); $w.Write([int16]32)
    foreach ($i in 1..6) { $w.Write([int]0) }
    for ($y = $size - 1; $y -ge 0; $y--) { $w.Write($pixels, $y * $row, $row) }
    $w.Write((New-Object byte[] ([int][Math]::Ceiling($size / 32) * 4 * $size)))
    $w.Flush()
    , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$parts = foreach ($s in $sizes) { , (Get-Bytes (New-Picture $s) $s) }
$file = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $file
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$at = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $edge = [byte]($sizes[$i] % 256)  # 0 means 256
    $w.Write($edge); $w.Write($edge); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$parts[$i].Length); $w.Write([int]$at)
    $at += $parts[$i].Length
}
foreach ($p in $parts) { $w.Write([byte[]]$p) }
$w.Flush()
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out), $file.ToArray())
