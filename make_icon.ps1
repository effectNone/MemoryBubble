# make_icon.ps1 - draws the Memory Bubble app icon and writes bubble.ico.
# Multi-size icon: classic 32-bit DIB frames for 16..128 px and a PNG frame for 256 px.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File make_icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$icoPath = Join-Path $dir 'bubble.ico'

function New-RoundBrush([float]$cx, [float]$cy, [float]$alpha) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddEllipse(($cx - 92), ($cy - 92), 184, 184)
    $brush = New-Object System.Drawing.Drawing2D.PathGradientBrush($path)
    $brush.CenterPoint = New-Object System.Drawing.PointF(($cx - 16), ($cy - 26))
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend(4)
    $blend.Positions = [single[]]@(0.0, 0.38, 0.78, 1.0)
    $blend.Colors = [System.Drawing.Color[]]@(
        [System.Drawing.Color]::FromArgb($alpha, 222, 248, 255),
        [System.Drawing.Color]::FromArgb($alpha, 122, 218, 255),
        [System.Drawing.Color]::FromArgb($alpha, 48, 150, 246),
        [System.Drawing.Color]::FromArgb($alpha, 24, 96, 216)
    )
    $brush.InterpolationColors = $blend
    return $brush
}

function Draw-MainBubble($g) {
    # soft azure body
    $bodyPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bodyPath.AddEllipse(26, 48, 184, 184)
    $body = New-Object System.Drawing.Drawing2D.PathGradientBrush($bodyPath)
    $body.CenterPoint = New-Object System.Drawing.PointF(98, 112)
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend(4)
    $blend.Positions = [single[]]@(0.0, 0.36, 0.76, 1.0)
    $blend.Colors = [System.Drawing.Color[]]@(
        [System.Drawing.Color]::FromArgb(252, 224, 249, 255),
        [System.Drawing.Color]::FromArgb(250, 130, 220, 255),
        [System.Drawing.Color]::FromArgb(250, 50, 152, 247),
        [System.Drawing.Color]::FromArgb(252, 22, 92, 214)
    )
    $body.InterpolationColors = $blend
    $g.FillPath($body, $bodyPath)
    $body.Dispose()

    # defined rim + bright upper-left edge
    $rim = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(150, 16, 82, 190), 4.5)
    $rim.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawEllipse($rim, 27.5, 49.5, 181, 181)
    $rim.Dispose()

    $edge = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(135, 255, 255, 255), 3.2)
    $edge.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $edge.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($edge, 34, 56, 168, 168, 190, 78)
    $edge.Dispose()

    # translucent lower-right bounce glow
    $glow = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(95, 190, 242, 255), 6.0)
    $glow.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $glow.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawArc($glow, 46, 68, 144, 144, 28, 52)
    $glow.Dispose()

    # big tilted glossy highlight
    $state = $g.Save()
    $g.TranslateTransform(86, 92)
    $g.RotateTransform(-34)
    $hl = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(215, 255, 255, 255))
    $g.FillEllipse($hl, -37, -13, 74, 26)
    $hl.Dispose()
    $g.Restore($state)

    # small companion highlight
    $dot = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(205, 255, 255, 255))
    $g.FillEllipse($dot, 146, 74, 13, 13)
    $dot.Dispose()
}

function Draw-Orb($g, [float]$cx, [float]$cy, [float]$r) {
    $rect = New-Object System.Drawing.RectangleF(($cx - $r), ($cy - $r), ($r * 2), ($r * 2))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddEllipse($rect)
    $brush = New-Object System.Drawing.Drawing2D.PathGradientBrush($path)
    $brush.CenterPoint = New-Object System.Drawing.PointF(($cx - $r * 0.32), ($cy - $r * 0.36))
    $blend = New-Object System.Drawing.Drawing2D.ColorBlend(3)
    $blend.Positions = [single[]]@(0.0, 0.55, 1.0)
    $blend.Colors = [System.Drawing.Color[]]@(
        [System.Drawing.Color]::FromArgb(248, 236, 252, 255),
        [System.Drawing.Color]::FromArgb(240, 112, 210, 255),
        [System.Drawing.Color]::FromArgb(245, 34, 122, 228)
    )
    $brush.InterpolationColors = $blend
    $g.FillPath($brush, $path)
    $brush.Dispose()
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(150, 18, 88, 194), [Math]::Max(2.0, $r * 0.13))
    $g.DrawEllipse($pen, $rect)
    $pen.Dispose()
    $sp = $g.Save()
    $g.TranslateTransform(($cx - $r * 0.34), ($cy - $r * 0.38))
    $g.RotateTransform(-34)
    $hb = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(225, 255, 255, 255))
    $g.FillEllipse($hb, (-$r * 0.34), (-$r * 0.15), ($r * 0.68), ($r * 0.30))
    $hb.Dispose()
    $g.Restore($sp)
}

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform(($size / 256.0), ($size / 256.0))

    Draw-MainBubble $g
    # companion bubbles; the tiniest frame drops the extra sparkle to stay readable
    Draw-Orb $g 206 61 25
    if ($size -ge 24) { Draw-Orb $g 229 21 12 }
    $g.Dispose()
    return $bmp
}

function Get-DibBytes($bmp) {
    $w = $bmp.Width
    $h = $bmp.Height
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $raw = New-Object byte[] ($data.Stride * $h)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $raw, 0, $raw.Length)
    } finally {
        $bmp.UnlockBits($data)
    }
    $rowBytes = $w * 4
    $maskBytes = ([int][Math]::Floor(($w + 31) / 32)) * 4
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    # BITMAPINFOHEADER
    $bw.Write([uint32]40)
    $bw.Write([int32]$w)
    $bw.Write([int32]($h * 2))
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]0)
    $bw.Write([uint32]($rowBytes * $h))
    $bw.Write([int32]0)
    $bw.Write([int32]0)
    $bw.Write([uint32]0)
    $bw.Write([uint32]0)
    # XOR pixels, bottom-up
    for ($y = $h - 1; $y -ge 0; $y--) {
        $bw.Write($raw, ($y * $rowBytes), $rowBytes)
    }
    # AND mask, bottom-up, 1 bit per pixel (1 = transparent)
    for ($y = $h - 1; $y -ge 0; $y--) {
        $mask = New-Object byte[] $maskBytes
        for ($x = 0; $x -lt $w; $x++) {
            $a = $raw[$y * $rowBytes + $x * 4 + 3]
            if ($a -lt 8) {
                $mask[[int][Math]::Floor($x / 8)] = $mask[[int][Math]::Floor($x / 8)] -bor (0x80 -shr ($x % 8))
            }
        }
        $bw.Write($mask, 0, $maskBytes)
    }
    $bw.Flush()
    $bytes = $ms.ToArray()
    $bw.Dispose()
    $ms.Dispose()
    return $bytes
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    if ($s -ge 256) { $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png) }
    else {
        $dib = Get-DibBytes $bmp
        $ms.Write($dib, 0, $dib.Length)
    }
    $frames += [pscustomobject]@{ Size = $s; Data = $ms.ToArray() }
    $ms.Dispose()
    $bmp.Dispose()
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($out)
$w.Write([uint16]0)            # reserved
$w.Write([uint16]1)            # type: icon
$w.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { 0 } else { $f.Size }
    $w.Write([byte]$dim)
    $w.Write([byte]$dim)
    $w.Write([byte]0)
    $w.Write([byte]0)
    $w.Write([uint16]1)
    $w.Write([uint16]32)
    $w.Write([uint32]$f.Data.Length)
    $w.Write([uint32]$offset)
    $offset += $f.Data.Length
}
foreach ($f in $frames) { $w.Write($f.Data, 0, $f.Data.Length) }
$w.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $out.ToArray())
$w.Dispose()
$out.Dispose()
Write-Output ('WROTE ' + $icoPath + ' bytes=' + (Get-Item -LiteralPath $icoPath).Length + ' frames=' + (($frames | ForEach-Object { $_.Size }) -join ','))
