# Draws the app icon and saves every size Windows asks for into one .ico file.
param([string]$Out = "$PSScriptRoot\src\app.ico")
Add-Type -AssemblyName System.Drawing
function New-Art([int]$n) {
    $b = New-Object Drawing.Bitmap $n, $n
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $s = $n / 256.0
    function P($x, $y) { New-Object Drawing.PointF ($x * $s), ($y * $s) }
    $d = 112 * $s; $a = 10 * $s; $e = 246 * $s - $d
    $box = New-Object Drawing.Drawing2D.GraphicsPath
    $box.AddArc($a, $a, $d, $d, 180, 90); $box.AddArc($e, $a, $d, $d, 270, 90)
    $box.AddArc($e, $e, $d, $d, 0, 90); $box.AddArc($a, $e, $d, $d, 90, 90); $box.CloseFigure()
    $sky = New-Object Drawing.Drawing2D.LinearGradientBrush (P 0 0), (P 0 256), ([Drawing.Color]::FromArgb(0x2B, 0x9C, 0xF2)), ([Drawing.Color]::FromArgb(0x8A, 0xDB, 0xFF))
    $g.FillPath($sky, $box)
    $g.SetClip($box)
    $sun = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0xFF, 0xD8, 0x5C))
    $g.FillEllipse($sun, [single](150 * $s), [single](48 * $s), [single](56 * $s), [single](56 * $s))
    $back = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0x1D, 0x6F, 0xB8))
    $g.FillPolygon($back, [Drawing.PointF[]]@((P 90 256), (P 182 122), (P 270 256)))
    $front = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0x0E, 0x3F, 0x73))
    $g.FillPolygon($front, [Drawing.PointF[]]@((P -20 256), (P 96 92), (P 206 256)))
    $snow = New-Object Drawing.SolidBrush ([Drawing.Color]::White)
    $g.FillPolygon($snow, [Drawing.PointF[]]@((P 96 92), (P 66 135), (P 84 148), (P 98 134), (P 112 148), (P 126 136)))
    $g.Dispose(); $b
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$blobs = @()
foreach ($n in $sizes) {
    $b = New-Art $n; $m = New-Object IO.MemoryStream
    if ($n -ge 128) { $b.Save($m, [Drawing.Imaging.ImageFormat]::Png) }
    else {
        # Small sizes use the classic bitmap layout, which every part of Windows can read.
        $w = New-Object IO.BinaryWriter $m
        $w.Write([int]40); $w.Write([int]$n); $w.Write([int]($n * 2)); $w.Write([int16]1); $w.Write([int16]32)
        $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
        for ($y = $n - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $n; $x++) { $w.Write([int]$b.GetPixel($x, $y).ToArgb()) } }
        $w.Write((New-Object byte[] ([int]([math]::Ceiling($n / 32.0) * 4 * $n)))); $w.Flush()
    }
    $blobs += , $m.ToArray(); $b.Dispose()
}
$f = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $f
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$off = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $w.Write([byte]($sizes[$i] % 256)); $w.Write([byte]($sizes[$i] % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$blobs[$i].Length); $w.Write([int]$off); $off += $blobs[$i].Length
}
foreach ($x in $blobs) { $w.Write($x) }
$w.Flush(); [IO.File]::WriteAllBytes($Out, $f.ToArray())
