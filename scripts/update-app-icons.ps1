[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$source = Join-Path $projectRoot 'assets\secondo.png'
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
    # The EXE, WPF windows, tray, shortcuts and installer share this ICO. It is
    # drawn per size (no bezel at 16-32 px), so it is copied, not resampled.
    Copy-Item -LiteralPath (Join-Path $projectRoot 'assets\brand\secondo.ico') `
        -Destination (Join-Path $projectRoot 'windows\src\Secondo.App\Assets\Secondo.ico') -Force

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

Write-Host 'Windows, Android and iOS icons updated from assets\brand.'
