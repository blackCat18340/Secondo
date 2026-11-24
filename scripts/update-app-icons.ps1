[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$source = Join-Path $projectRoot 'assets\screenbridge.png'
$flutter = Join-Path $projectRoot '.tools\flutter\bin\flutter.bat'
$env:PUB_CACHE = Join-Path $projectRoot '.tools\pub-cache'

Add-Type -AssemblyName System.Drawing
$image = [System.Drawing.Image]::FromFile($source)
function ConvertTo-IconPng([int]$size) {
    $bitmap = New-Object System.Drawing.Bitmap($size, $size)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $buffer = New-Object System.IO.MemoryStream
    try {
        $graphics.InterpolationMode = 'HighQualityBicubic'
        $graphics.PixelOffsetMode = 'HighQuality'
        $attributes = New-Object System.Drawing.Imaging.ImageAttributes
        try {
            $attributes.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
            $graphics.DrawImage($image, [System.Drawing.Rectangle]::new(0, 0, $size, $size),
                0, 0, $image.Width, $image.Height, [System.Drawing.GraphicsUnit]::Pixel, $attributes)
        }
        finally { $attributes.Dispose() }
        $bitmap.Save($buffer, [System.Drawing.Imaging.ImageFormat]::Png)
        return ,$buffer.ToArray()
    }
    finally { $buffer.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
}

try {
    # The EXE, WPF windows, tray, shortcuts and installer share this ICO.
    $sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
    $images = @($sizes | ForEach-Object { ,(ConvertTo-IconPng $_) })
    $icoPath = Join-Path $projectRoot 'windows\src\ScreenBridge.App\Assets\ScreenBridge.ico'
    $stream = [System.IO.File]::Create($icoPath)
    $writer = [System.IO.BinaryWriter]::new($stream)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($index = 0; $index -lt $sizes.Count; $index++) {
            $dimension = if ($sizes[$index] -eq 256) { 0 } else { $sizes[$index] }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$images[$index].Length); $writer.Write([uint32]$offset)
            $offset += $images[$index].Length
        }
        foreach ($bytes in $images) { $writer.Write([byte[]]$bytes) }
    }
    finally { $writer.Dispose(); $stream.Dispose() }

    $launchRoot = Join-Path $projectRoot 'mobile\ios\Runner\Assets.xcassets\LaunchImage.imageset'
    [System.IO.File]::WriteAllBytes((Join-Path $launchRoot 'LaunchImage.png'), (ConvertTo-IconPng 72))
    [System.IO.File]::WriteAllBytes((Join-Path $launchRoot 'LaunchImage@2x.png'), (ConvertTo-IconPng 144))
    [System.IO.File]::WriteAllBytes((Join-Path $launchRoot 'LaunchImage@3x.png'), (ConvertTo-IconPng 216))
}
finally { $image.Dispose() }

Push-Location (Join-Path $projectRoot 'mobile')
try {
    & $flutter pub run flutter_launcher_icons
    if ($LASTEXITCODE -ne 0) { throw 'Mobile icon generation failed.' }
}
finally { Pop-Location }

Write-Host 'Windows, Android and iOS icons updated from assets\screenbridge.png.'
