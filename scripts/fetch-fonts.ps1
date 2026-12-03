[CmdletBinding()]
param()

# Downloads the media panel fonts listed in assets/fonts/catalog.json into
# .tools/fonts, one folder per font with its licence, and checks every file
# against the catalog's SHA-256. The files are not kept in the repository:
# together they are a few hundred megabytes.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$catalog = Get-Content -LiteralPath (Join-Path $projectRoot 'assets/fonts/catalog.json') -Raw -Encoding utf8 | ConvertFrom-Json
$fontsRoot = Join-Path $projectRoot '.tools/fonts'

function Get-Download([string]$Uri, [string]$Path) {
    if (Test-Path -LiteralPath $Path) { return }
    New-Item -ItemType Directory -Path (Split-Path $Path -Parent) -Force | Out-Null
    # -OutFile reads brackets as wildcards, and many variable fonts are
    # named Family[wght].ttf, so the download lands under a plain name first.
    $partial = Join-Path (Split-Path $Path -Parent) "download-$([guid]::NewGuid().ToString('N')).part"
    Invoke-WebRequest -Uri $Uri -OutFile $partial -UseBasicParsing -Headers @{ 'User-Agent' = 'secondo-font-fetch' }
    Move-Item -LiteralPath $partial -Destination $Path -Force
}

$fetched = 0
foreach ($font in $catalog.fonts) {
    $folder = Join-Path $fontsRoot $font.id
    $path = Join-Path $folder $font.file
    $existed = Test-Path -LiteralPath $path
    Get-Download $font.url $path
    if ($font.licenceUrl) { Get-Download $font.licenceUrl (Join-Path $folder 'LICENSE.txt') }
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $font.sha256) {
        Remove-Item -LiteralPath $path -Force
        throw "Font $($font.id) does not match the catalog (got $hash). Delete .tools/fonts/$($font.id) and run again."
    }
    if (-not $existed) { $fetched++ }
}
Write-Host "Fonts: $($catalog.fonts.Count) ready in .tools/fonts ($fetched downloaded)."
