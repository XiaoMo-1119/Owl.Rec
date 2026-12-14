$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$frontendLogo = Join-Path $repoRoot "src\frontend\public\owlrec-logo.png"
$appAssetsDir = Join-Path $repoRoot "src\OwlRec.App\Assets"
$appLogo = Join-Path $appAssetsDir "owlrec-logo.png"
$appIco = Join-Path $appAssetsDir "owlrec.ico"
$docsLogo = Join-Path $repoRoot "docs\images\logo.png"

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $frontendLogo) | Out-Null
New-Item -ItemType Directory -Force -Path $appAssetsDir | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $docsLogo) | Out-Null

Add-Type -AssemblyName System.Drawing

function New-MinimalistOwlBitmap([int]$size) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $s = $size / 100.0
    function Pt([double]$x, [double]$y) {
        return [System.Drawing.PointF]::new([float]($x * $s), [float]($y * $s))
    }

    $strokeBoost = if ($size -le 24) { 1.24 } elseif ($size -le 48) { 1.1 } else { 1.0 }
    $whiteBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    $clearBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::Transparent)
    $clearPen = [System.Drawing.Pen]::new([System.Drawing.Color]::Transparent, [float](3.6 * $strokeBoost * $s))
    $clearPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $clearPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    # 1. Unmistakable Minimalist White Owl Silhouette:
    #    V-arched feathered owl brow tufts + compact round owl head + folded side wings + rounded tail
    $body = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $body.StartFigure()
    $body.AddCurve([System.Drawing.PointF[]]@(
        (Pt 15 16),
        (Pt 27 20),
        (Pt 39 23),
        (Pt 50 27),
        (Pt 61 23),
        (Pt 73 20),
        (Pt 85 16)
    ), 0.35)
    # Continuous smooth folded owl wings down both sides into rounded tail at bottom center
    $body.AddCurve([System.Drawing.PointF[]]@(
        (Pt 85 16),
        (Pt 81 30),
        (Pt 87 52),
        (Pt 83 76),
        (Pt 67 89),
        (Pt 50 94),
        (Pt 33 89),
        (Pt 17 76),
        (Pt 13 52),
        (Pt 19 30),
        (Pt 15 16)
    ), 0.4)
    $body.CloseFigure()
    $g.FillPath($whiteBrush, $body)
    $body.Dispose()

    # 2. Classic Owl Facial Mask (two big touching owl spectacle discs) + hooked beak + wing contours
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy

    $eyeR = 13.8
    $g.FillEllipse($clearBrush, [float]((34 - $eyeR) * $s), [float]((43 - $eyeR) * $s), [float](2 * $eyeR * $s), [float](2 * $eyeR * $s))
    $g.FillEllipse($clearBrush, [float]((66 - $eyeR) * $s), [float]((43 - $eyeR) * $s), [float](2 * $eyeR * $s), [float](2 * $eyeR * $s))

    # Crisp hooked diamond owl beak sitting right between the lower inner curves of the spectacles
    $beak = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $beak.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 50 47),
        (Pt 56 54.5),
        (Pt 50 67),
        (Pt 44 54.5)
    ))
    $g.FillPath($clearBrush, $beak)
    $beak.Dispose()

    # Clean folded owl wing separation arcs starting near temples and tapering toward lower chest
    $leftWingSlit = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $leftWingSlit.AddCurve([System.Drawing.PointF[]]@(
        (Pt 14 48),
        (Pt 27 61),
        (Pt 35 84)
    ), 0.45)
    $g.DrawPath($clearPen, $leftWingSlit)
    $leftWingSlit.Dispose()

    $rightWingSlit = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $rightWingSlit.AddCurve([System.Drawing.PointF[]]@(
        (Pt 86 48),
        (Pt 73 61),
        (Pt 65 84)
    ), 0.45)
    $g.DrawPath($clearPen, $rightWingSlit)
    $rightWingSlit.Dispose()

    # 3. Restore SourceOver for focused owl pupils centered inside the eye spectacles
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver
    $pupilR = 5.4 * $strokeBoost
    $g.FillEllipse($whiteBrush, [float]((34.8 - $pupilR) * $s), [float]((43.2 - $pupilR) * $s), [float](2 * $pupilR * $s), [float](2 * $pupilR * $s))
    $g.FillEllipse($whiteBrush, [float]((65.2 - $pupilR) * $s), [float]((43.2 - $pupilR) * $s), [float](2 * $pupilR * $s), [float](2 * $pupilR * $s))

    $clearPen.Dispose()
    $clearBrush.Dispose()
    $whiteBrush.Dispose()
    $g.Dispose()
    return $bmp
}

function Save-OwlPng([int]$sz, [string]$outPath) {
    $bmp = New-MinimalistOwlBitmap $sz
    try {
        $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $bmp.Dispose()
    }
}

function New-RoundedRectPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Get-NonTransparentBounds([System.Drawing.Bitmap]$bmp) {
    $minX = $bmp.Width
    $minY = $bmp.Height
    $maxX = -1
    $maxY = -1
    for ($y = 0; $y -lt $bmp.Height; $y++) {
        for ($x = 0; $x -lt $bmp.Width; $x++) {
            if ($bmp.GetPixel($x, $y).A -gt 8) {
                if ($x -lt $minX) { $minX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }
    if ($maxX -lt $minX -or $maxY -lt $minY) {
        return [System.Drawing.Rectangle]::new(0, 0, $bmp.Width, $bmp.Height)
    }
    return [System.Drawing.Rectangle]::new($minX, $minY, $maxX - $minX + 1, $maxY - $minY + 1)
}

function New-AppTileIconBitmap([int]$size, [System.Drawing.Bitmap]$owlSource, [System.Drawing.Rectangle]$owlTrimRect) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $u = $size / 128.0
    $inset = 0.75 * $u
    $rectSize = 126.5 * $u
    $radius = 27.0 * $u

    $tilePath = New-RoundedRectPath $inset $inset $rectSize $rectSize $radius
    try {
        # Diagonal obsidian-navy gradient matching Owl.Rec dark-neon palette while filling taskbar bounds
        $bgBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
            [System.Drawing.PointF]::new($inset, $inset),
            [System.Drawing.PointF]::new($inset + $rectSize, $inset + $rectSize),
            [System.Drawing.Color]::FromArgb(255, 0x1A, 0x27, 0x44),
            [System.Drawing.Color]::FromArgb(255, 0x0A, 0x0F, 0x1D))
        $blend = [System.Drawing.Drawing2D.ColorBlend]::new()
        $blend.Colors = @(
            [System.Drawing.Color]::FromArgb(255, 0x1A, 0x27, 0x44),
            [System.Drawing.Color]::FromArgb(255, 0x0F, 0x17, 0x2A),
            [System.Drawing.Color]::FromArgb(255, 0x0A, 0x0F, 0x1D)
        )
        $blend.Positions = @([float]0.0, [float]0.55, [float]1.0)
        $bgBrush.InterpolationColors = $blend
        $g.FillPath($bgBrush, $tilePath)
        $bgBrush.Dispose()

        # Subtle radial cyan/violet inner glow clipped inside tile
        $g.SetClip($tilePath)
        $glowPath = [System.Drawing.Drawing2D.GraphicsPath]::new()
        $glowPath.AddEllipse([float](4 * $u), [float](-8 * $u), [float](120 * $u), [float](120 * $u))
        $glowBrush = [System.Drawing.Drawing2D.PathGradientBrush]::new($glowPath)
        $glowBrush.CenterPoint = [System.Drawing.PointF]::new([float](64 * $u), [float](52 * $u))
        $glowBrush.CenterColor = [System.Drawing.Color]::FromArgb(68, 0x82, 0xDB, 0xF7)
        $glowBrush.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 0x09, 0x0D, 0x18))
        $g.FillPath($glowBrush, $glowPath)
        $glowBrush.Dispose()
        $glowPath.Dispose()

        # Top specular highlight hairline
        if ($size -ge 24) {
            $hairPen = [System.Drawing.Pen]::new([System.Drawing.Color]::FromArgb(56, 255, 255, 255), [float][Math]::Max(1.0, 1.2 * $u))
            $hairPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
            $hairPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
            $g.DrawLine($hairPen, [float](24 * $u), [float](7 * $u), [float](104 * $u), [float](7 * $u))
            $hairPen.Dispose()
        }
        $g.ResetClip()

        # Gradient cyan -> violet neon outline
        $ringWidth = [float][Math]::Max($(if ($size -le 24) { 1.4 } else { 1.8 }), 2.8 * $u)
        $ringBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
            [System.Drawing.PointF]::new($inset, $inset),
            [System.Drawing.PointF]::new($inset + $rectSize, $inset + $rectSize),
            [System.Drawing.Color]::FromArgb(255, 0x82, 0xDB, 0xF7),
            [System.Drawing.Color]::FromArgb(200, 0xA6, 0xB0, 0xF2))
        $ringPen = [System.Drawing.Pen]::new($ringBrush, $ringWidth)
        $g.DrawPath($ringPen, $tilePath)
        $ringPen.Dispose()
        $ringBrush.Dispose()
    }
    finally {
        $tilePath.Dispose()
    }

    # Composite trimmed exact in-app pure-white owl PNG at bold taskbar-filling scale (~75% of canvas)
    $maxOwlDim = 96.0 * $u
    $aspect = $owlTrimRect.Width / [double]$owlTrimRect.Height
    if ($aspect -ge 1.0) {
        $destW = $maxOwlDim
        $destH = $maxOwlDim / $aspect
    }
    else {
        $destH = $maxOwlDim
        $destW = $maxOwlDim * $aspect
    }
    $destX = ($size - $destW) / 2.0
    $destY = (($size - $destH) / 2.0) + (2.0 * $u)
    $destRect = [System.Drawing.RectangleF]::new([float]$destX, [float]$destY, [float]$destW, [float]$destH)
    $g.DrawImage($owlSource, $destRect, [System.Drawing.RectangleF]$owlTrimRect, [System.Drawing.GraphicsUnit]::Pixel)

    # Subtle REC coral dot & soft glow tucked neatly at top-right clear of ear tip
    $dotCx = 110.5 * $u
    $dotCy = 17.5 * $u
    $haloR = [Math]::Max(2.0, 6.8 * $u)
    $haloBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(58, 0xFB, 0x71, 0x85))
    $g.FillEllipse($haloBrush, [float]($dotCx - $haloR), [float]($dotCy - $haloR), [float](2 * $haloR), [float](2 * $haloR))
    $haloBrush.Dispose()

    $dotR = [Math]::Max(1.3, 4.0 * $u)
    $dotBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0xFB, 0x71, 0x85))
    $g.FillEllipse($dotBrush, [float]($dotCx - $dotR), [float]($dotCy - $dotR), [float](2 * $dotR), [float](2 * $dotR))
    $dotBrush.Dispose()

    $g.Dispose()
    return $bmp
}

function Get-AppTilePngBytes([int]$sz, [System.Drawing.Bitmap]$owlSource, [System.Drawing.Rectangle]$owlTrimRect) {
    $bmp = New-AppTileIconBitmap $sz $owlSource $owlTrimRect
    $ms = [System.IO.MemoryStream]::new()
    try {
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        return ,$ms.ToArray()
    }
    finally {
        $ms.Dispose()
        $bmp.Dispose()
    }
}

if (-not (Test-Path $appLogo)) {
    Save-OwlPng 256 $appLogo
}
if (-not (Test-Path $frontendLogo)) {
    Save-OwlPng 256 $frontendLogo
}

$owlSource = [System.Drawing.Bitmap]::FromFile($appLogo)
try {
    $owlTrimRect = Get-NonTransparentBounds $owlSource
    $docsBmp = New-AppTileIconBitmap 256 $owlSource $owlTrimRect
    try {
        $docsBmp.Save($docsLogo, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $docsBmp.Dispose()
    }

    $icoSizes = @(256, 128, 64, 48, 40, 32, 24, 16)
    $frames = @()
    foreach ($sz in $icoSizes) {
        $frames += [pscustomobject]@{
            Size = $sz
            Data = (Get-AppTilePngBytes $sz $owlSource $owlTrimRect)
        }
    }
}
finally {
    $owlSource.Dispose()
}

$fs = [System.IO.File]::Create($appIco)
$bw = [System.IO.BinaryWriter]::new($fs)
try {
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$frames.Count)

    $offset = 6 + (16 * $frames.Count)
    foreach ($f in $frames) {
        $dimByte = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
        $bw.Write($dimByte)
        $bw.Write($dimByte)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$f.Data.Length)
        $bw.Write([uint32]$offset)
        $offset += $f.Data.Length
    }
    foreach ($f in $frames) {
        $bw.Write($f.Data)
    }
}
finally {
    $bw.Dispose()
    $fs.Dispose()
}

Write-Host "Generated exact-owl tile icons (without altering in-app/tray owlrec-logo.png):"
Get-Item $frontendLogo, $appLogo, $appIco, $docsLogo | Select-Object FullName, Length
