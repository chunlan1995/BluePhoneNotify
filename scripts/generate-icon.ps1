$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$outDir = Join-Path $PSScriptRoot '..\src\Assets'
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }
$icoPath = Join-Path $outDir 'app.ico'

function New-BrandBitmap([int]$sz) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($sz * 0.05)
    $w = [float]($sz - $pad * 2)
    $r = [float]($sz * 0.24)
    $d = $r * 2.0

    $bgPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $bgPath.AddArc($pad, $pad, $d, $d, 180, 90)
    $bgPath.AddArc($pad + $w - $d, $pad, $d, $d, 270, 90)
    $bgPath.AddArc($pad + $w - $d, $pad + $w - $d, $d, $d, 0, 90)
    $bgPath.AddArc($pad, $pad + $w - $d, $d, $d, 90, 90)
    $bgPath.CloseFigure()

    $pt0 = New-Object System.Drawing.PointF -ArgumentList @(0.0, 0.0)
    $pt1 = New-Object System.Drawing.PointF -ArgumentList @([float]$sz, [float]$sz)
    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $pt0,
        $pt1,
        [System.Drawing.Color]::FromArgb(255, 22, 34, 62),
        [System.Drawing.Color]::FromArgb(255, 13, 18, 32)
    )
    $g.FillPath($bgBrush, $bgPath)

    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(230, 59, 130, 246), [float][Math]::Max(1.0, $sz * 0.045))
    $g.DrawPath($borderPen, $bgPath)

    # Stylized phone screen + gaming crosshair spark
    $pw = [float]($sz * 0.42)
    $ph = [float]($sz * 0.60)
    $px = [float](($sz - $pw) / 2.0)
    $py = [float](($sz - $ph) / 2.0)
    $pr = [float]($sz * 0.08)
    $pd = $pr * 2.0

    $phonePath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $phonePath.AddArc($px, $py, $pd, $pd, 180, 90)
    $phonePath.AddArc([float]($px + $pw - $pd), $py, $pd, $pd, 270, 90)
    $phonePath.AddArc([float]($px + $pw - $pd), [float]($py + $ph - $pd), $pd, $pd, 0, 90)
    $phonePath.AddArc($px, [float]($py + $ph - $pd), $pd, $pd, 90, 90)
    $phonePath.CloseFigure()

    $sp0 = New-Object System.Drawing.PointF -ArgumentList @($px, $py)
    $sp1 = New-Object System.Drawing.PointF -ArgumentList @([float]($px + $pw), [float]($py + $ph))
    $screenBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $sp0,
        $sp1,
        [System.Drawing.Color]::FromArgb(245, 59, 130, 246),
        [System.Drawing.Color]::FromArgb(245, 37, 99, 235)
    )
    $g.FillPath($screenBrush, $phonePath)
    $phonePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(245, 191, 219, 254), [Math]::Max(1.0, $sz * 0.035))
    $g.DrawPath($phonePen, $phonePath)

    # Center crosshair ring + dot
    $cx = [float]($sz / 2.0)
    $cy = [float]($sz / 2.0)
    $cr = [float]($sz * 0.11)
    $crossPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [Math]::Max(1.0, $sz * 0.04))
    $g.DrawEllipse($crossPen, $cx - $cr, $cy - $cr, $cr * 2, $cr * 2)
    $dotBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 96, 239, 255))
    $dr = [float][Math]::Max(1.2, $sz * 0.042)
    $g.FillEllipse($dotBrush, $cx - $dr, $cy - $dr, $dr * 2, $dr * 2)

    $dotBrush.Dispose(); $crossPen.Dispose(); $phonePen.Dispose(); $screenBrush.Dispose()
    $phonePath.Dispose(); $borderPen.Dispose(); $bgBrush.Dispose(); $bgPath.Dispose(); $g.Dispose()
    return $bmp
}

$sizes = @(16, 32, 48, 256)
$pngPayloads = New-Object System.Collections.Generic.List[byte[]]
foreach ($s in $sizes) {
    $b = New-BrandBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngPayloads.Add($ms.ToArray())
    $ms.Dispose()
    $b.Dispose()
}

$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0) # Reserved
$bw.Write([uint16]1) # ICO type
$bw.Write([uint16]$sizes.Count)

$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bytes = $pngPayloads[$i]
    $dimByte = if ($s -ge 256) { [byte]0 } else { [byte]$s }
    $bw.Write($dimByte)
    $bw.Write($dimByte)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($bytes in $pngPayloads) {
    $bw.Write($bytes)
}
$bw.Flush()
$bw.Dispose()
$fs.Dispose()
Write-Output "Generated multi-resolution icon: $icoPath ($((Get-Item $icoPath).Length) bytes)"
