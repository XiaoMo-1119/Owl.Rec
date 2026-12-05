$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$frontendLogo = Join-Path $repoRoot "src\frontend\public\owlrec-logo.png"
$appAssetsDir = Join-Path $repoRoot "src\OwlRec.App\Assets"
$appLogo = Join-Path $appAssetsDir "owlrec-logo.png"
$appIco = Join-Path $appAssetsDir "owlrec.ico"

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $frontendLogo) | Out-Null
New-Item -ItemType Directory -Force -Path $appAssetsDir | Out-Null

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

    # 1. Circular minimalist owl head silhouette + subtle symmetrical ear tufts
    $headRect = [System.Drawing.RectangleF]::new([float](10 * $s), [float](14 * $s), [float](80 * $s), [float](80 * $s))
    $g.FillEllipse($whiteBrush, $headRect)

    # Compact rounded-edge owl ear tufts seamlessly anchored into upper-left / upper-right of the circle
    $leftEar = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $leftEar.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 16 14),
        (Pt 36 20),
        (Pt 15 36)
    ))
    $g.FillPath($whiteBrush, $leftEar)
    $leftEar.Dispose()

    $rightEar = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $rightEar.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 84 14),
        (Pt 64 20),
        (Pt 85 36)
    ))
    $g.FillPath($whiteBrush, $rightEar)
    $rightEar.Dispose()

    # 2. Carve two large circular owl eye discs (clean negative space for maximum legibility at 16px-256px)
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $eyeR = 13.4
    $g.FillEllipse($clearBrush, [float]((33.5 - $eyeR) * $s), [float]((50.5 - $eyeR) * $s), [float](2 * $eyeR * $s), [float](2 * $eyeR * $s))
    $g.FillEllipse($clearBrush, [float]((66.5 - $eyeR) * $s), [float]((50.5 - $eyeR) * $s), [float](2 * $eyeR * $s), [float](2 * $eyeR * $s))

    # Minimalist inverted-triangle owl beak cutout centered cleanly below the brow bridge
    $beak = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $beak.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 43.5 63),
        (Pt 56.5 63),
        (Pt 50 76.5)
    ))
    $g.FillPath($clearBrush, $beak)
    $beak.Dispose()

    # 3. Restore SourceOver for crisp circular white pupils centered inside each eye cavity
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver
    $pupilR = 5.4 * $strokeBoost
    $g.FillEllipse($whiteBrush, [float]((34.5 - $pupilR) * $s), [float]((50.5 - $pupilR) * $s), [float](2 * $pupilR * $s), [float](2 * $pupilR * $s))
    $g.FillEllipse($whiteBrush, [float]((65.5 - $pupilR) * $s), [float]((50.5 - $pupilR) * $s), [float](2 * $pupilR * $s), [float](2 * $pupilR * $s))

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

function Get-OwlPngBytes([int]$sz) {
    $bmp = New-MinimalistOwlBitmap $sz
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

Save-OwlPng 256 $frontendLogo
Save-OwlPng 256 $appLogo

$icoSizes = @(256, 128, 64, 48, 32, 24, 16)
$frames = @()
foreach ($sz in $icoSizes) {
    $frames += [pscustomobject]@{
        Size = $sz
        Data = (Get-OwlPngBytes $sz)
    }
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

Write-Host "Generated esports minimalist white owl icons:"
Get-Item $frontendLogo, $appLogo, $appIco | Select-Object FullName, Length
