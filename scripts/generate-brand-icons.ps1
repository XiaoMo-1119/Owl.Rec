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

    $strokeBoost = if ($size -le 24) { 1.28 } elseif ($size -le 48) { 1.12 } else { 1.0 }
    $whiteBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    $clearBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::Transparent)

    # 1. Outer sleek owl head/crest + shield body silhouette
    $body = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $body.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 14 14),   # Left sharp ear horn
        (Pt 38 25),   # Left inner brow root
        (Pt 50 18),   # Center crown crest
        (Pt 62 25),   # Right inner brow root
        (Pt 86 14),   # Right sharp ear horn
        (Pt 88 46),   # Right temple / shoulder
        (Pt 74 78),   # Right lower wing
        (Pt 50 93),   # Tail tip
        (Pt 26 78),   # Left lower wing
        (Pt 12 46)    # Left temple / shoulder
    ))
    $g.FillPath($whiteBrush, $body)
    $body.Dispose()

    # 2. Carve angular fierce owl facial mask & eyes (pure negative space so it looks razor-sharp at 16px)
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy

    # Left eye socket (sleek tilted owl eye cavity)
    $lSocket = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $lSocket.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 22 33),
        (Pt 45 41),
        (Pt 43 56),
        (Pt 24 54)
    ))
    $g.FillPath($clearBrush, $lSocket)
    $lSocket.Dispose()

    # Right eye socket
    $rSocket = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $rSocket.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 78 33),
        (Pt 55 41),
        (Pt 57 56),
        (Pt 76 54)
    ))
    $g.FillPath($clearBrush, $rSocket)
    $rSocket.Dispose()

    # 3. Restore SourceOver for glowing circular owl pupils & sharp diamond beak
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver
    $pupilR = 5.2 * $strokeBoost
    $g.FillEllipse($whiteBrush, [float]((34.5 - $pupilR) * $s), [float]((45.5 - $pupilR) * $s), [float](2 * $pupilR * $s), [float](2 * $pupilR * $s))
    $g.FillEllipse($whiteBrush, [float]((65.5 - $pupilR) * $s), [float]((45.5 - $pupilR) * $s), [float](2 * $pupilR * $s), [float](2 * $pupilR * $s))

    # Carve beak outline & draw crisp white beak
    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $beakHole = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $beakHole.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 50 47),
        (Pt 57.5 55),
        (Pt 50 68),
        (Pt 42.5 55)
    ))
    $g.FillPath($clearBrush, $beakHole)
    $beakHole.Dispose()

    $g.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver
    $beakCore = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $beakCore.AddPolygon([System.Drawing.PointF[]]@(
        (Pt 50 50.5),
        (Pt 54 55.5),
        (Pt 50 64.5),
        (Pt 46 55.5)
    ))
    $g.FillPath($whiteBrush, $beakCore)
    $beakCore.Dispose()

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
