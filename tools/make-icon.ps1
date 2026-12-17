# Renders the StepTrail app icon (mouse pointer with click rays on #3F4AB8) into StepTrail\Assets\StepTrail.ico.
# Usage: .\tools\make-icon.ps1   (optional: -PreviewPng icon.png)
param([string]$OutIco = (Join-Path $PSScriptRoot '..\StepTrail\Assets\StepTrail.ico'), [string]$PreviewPng)
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$blue = [Windows.Media.Color]::FromRgb(0x3F, 0x4A, 0xB8)
$blueBrush = New-Object Windows.Media.SolidColorBrush $blue
$white = [Windows.Media.Brushes]::White

# Icon 2 "Klick" in a 64x64 design grid
$cursor = [Windows.Media.Geometry]::Parse('M27,25 L27,52.2 L34.2,45.8 L39,57 L43.8,54.92 L39.16,44.2 L47.8,44.2 Z')
$rays   = [Windows.Media.Geometry]::Parse('M22,20 L15,13 M19,27 L10,27 M27,19 L27,10')
$pen = New-Object Windows.Media.Pen($white, 4)
$pen.StartLineCap = 'Round'; $pen.EndLineCap = 'Round'
$cursorPen = New-Object Windows.Media.Pen($white, 1)
$cursorPen.LineJoin = 'Round'

function Render([int]$size) {
    $dv = New-Object Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $s = $size / 64.0
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform($s, $s)))
    $dc.DrawRoundedRectangle($blueBrush, $null, (New-Object Windows.Rect(0, 0, 64, 64)), 14, 14)
    $dc.DrawGeometry($white, $cursorPen, $cursor)
    $dc.DrawGeometry($null, $pen, $rays)
    $dc.Pop()
    $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap($size, $size, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($dv)
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $ms = New-Object IO.MemoryStream
    $enc.Save($ms)
    return ,$ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = @(); foreach ($sz in $sizes) { $images += ,(Render $sz) }

# ICO container with PNG-compressed entries
$fs = [IO.File]::Create($OutIco)
$w = New-Object IO.BinaryWriter($fs)
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $data = $images[$i]
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$data.Length); $w.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $w.Write($data) }
$w.Close()

if ($PreviewPng) { [IO.File]::WriteAllBytes($PreviewPng, (Render 256)) }
"ok: $OutIco"

