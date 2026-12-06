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
