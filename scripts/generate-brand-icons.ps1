param(
    [string]$SourceImage = "C:/Users/Kaice Chou/.gemini/antigravity/brain/c0e806a5-e3a4-49be-81e3-bda8ab0e6cd0/.user_uploaded/media_1796502440727_6af8020a.jpg"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$frontendLogo = Join-Path $repoRoot "src\frontend\public\owlrec-logo.png"
$appAssetsDir = Join-Path $repoRoot "src\OwlRec.App\Assets"
$appLogo = Join-Path $appAssetsDir "owlrec-logo.png"
$appIco = Join-Path $appAssetsDir "owlrec.ico"

if (-not (Test-Path $SourceImage)) {
    throw "Source image not found: $SourceImage"
}

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $frontendLogo) | Out-Null
New-Item -ItemType Directory -Force -Path $appAssetsDir | Out-Null

Add-Type -AssemblyName System.Drawing

$srcBmp = [System.Drawing.Bitmap]::new($SourceImage)
try {
    $w = $srcBmp.Width
    $h = $srcBmp.Height
    $transparent = [System.Drawing.Bitmap]::new($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)

    $rect = [System.Drawing.Rectangle]::new(0, 0, $w, $h)
    $srcData = $srcBmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $dstData = $transparent.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::WriteOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)

    $byteCount = [Math]::Abs($srcData.Stride) * $h
    $bytes = [byte[]]::new($byteCount)
    [System.Runtime.InteropServices.Marshal]::Copy($srcData.Scan0, $bytes, 0, $byteCount)

    $minX = $w; $minY = $h; $maxX = -1; $maxY = -1

    for ($y = 0; $y -lt $h; $y++) {
        $rowOff = $y * $srcData.Stride
        for ($x = 0; $x -lt $w; $x++) {
            $idx = $rowOff + ($x * 4)
            $b = $bytes[$idx]
            $g = $bytes[$idx + 1]
            $r = $bytes[$idx + 2]
            $luma = (0.299 * $r) + (0.587 * $g) + (0.114 * $b)
            $norm = ($luma - 14.0) / 225.0
            if ($norm -lt 0.0) { $norm = 0.0 }
            if ($norm -gt 1.0) { $norm = 1.0 }
            $alpha = [int][Math]::Round($norm * 255.0)

            $bytes[$idx] = 255
            $bytes[$idx + 1] = 255
            $bytes[$idx + 2] = 255
            $bytes[$idx + 3] = [byte]$alpha

            if ($alpha -gt 8) {
                if ($x -lt $minX) { $minX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }

    [System.Runtime.InteropServices.Marshal]::Copy($bytes, 0, $dstData.Scan0, $byteCount)
    $srcBmp.UnlockBits($srcData)
    $transparent.UnlockBits($dstData)

    if ($maxX -lt $minX) {
        $minX = 0; $minY = 0; $maxX = $w - 1; $maxY = $h - 1
    }

    $cropW = $maxX - $minX + 1
    $cropH = $maxY - $minY + 1
    $side = [Math]::Max($cropW, $cropH)
    $pad = [int][Math]::Round($side * 0.04)
    $canvasSize = $side + ($pad * 2)

    $square = [System.Drawing.Bitmap]::new($canvasSize, $canvasSize, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $gSquare = [System.Drawing.Graphics]::FromImage($square)
    $gSquare.Clear([System.Drawing.Color]::Transparent)
    $gSquare.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $gSquare.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $gSquare.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality

    $destX = [int](($canvasSize - $cropW) / 2)
    $destY = [int](($canvasSize - $cropH) / 2)
    $gSquare.DrawImage(
        $transparent,
        [System.Drawing.Rectangle]::new($destX, $destY, $cropW, $cropH),
        [System.Drawing.Rectangle]::new($minX, $minY, $cropW, $cropH),
        [System.Drawing.GraphicsUnit]::Pixel
    )
    $gSquare.Dispose()
    $transparent.Dispose()

    function Save-ResizedPng([System.Drawing.Bitmap]$src, [int]$sz, [string]$outPath) {
        $bmp = [System.Drawing.Bitmap]::new($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.DrawImage($src, 0, 0, $sz, $sz)
        $g.Dispose()
        $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }

    function Get-ResizedPngBytes([System.Drawing.Bitmap]$src, [int]$sz) {
        $bmp = [System.Drawing.Bitmap]::new($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.DrawImage($src, 0, 0, $sz, $sz)
        $g.Dispose()
        $ms = [System.IO.MemoryStream]::new()
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        $arr = $ms.ToArray()
        $ms.Dispose()
        return ,$arr
    }

    Save-ResizedPng $square 256 $frontendLogo
    Save-ResizedPng $square 256 $appLogo

    # Build multi-resolution .ico (PNG frames inside ICO container)
    $icoSizes = @(256, 128, 64, 48, 32, 16)
    $frames = @()
    foreach ($sz in $icoSizes) {
        $frames += [pscustomobject]@{
            Size = $sz
            Data = (Get-ResizedPngBytes $square $sz)
        }
    }

    $fs = [System.IO.File]::Create($appIco)
    $bw = [System.IO.BinaryWriter]::new($fs)
    try {
        # ICONDIR
        $bw.Write([uint16]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]$frames.Count)

        $offset = 6 + (16 * $frames.Count)
        foreach ($f in $frames) {
            $dimByte = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
            $bw.Write($dimByte)              # bWidth
            $bw.Write($dimByte)              # bHeight
            $bw.Write([byte]0)               # bColorCount
            $bw.Write([byte]0)               # bReserved
            $bw.Write([uint16]1)             # wPlanes
            $bw.Write([uint16]32)            # wBitCount
            $bw.Write([uint32]$f.Data.Length)# dwBytesInRes
            $bw.Write([uint32]$offset)       # dwImageOffset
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

    $square.Dispose()
}
finally {
    $srcBmp.Dispose()
}

Write-Host "Generated brand icons:"
Get-Item $frontendLogo, $appLogo, $appIco | Select-Object FullName, Length
