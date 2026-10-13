[CmdletBinding()]
param()

# The interface had grown forty distinct dark colours doing the work of four
# surface levels, ten of them inside seven points of luminance of each other.
# Nobody can see the difference, so depth stopped carrying information and
# every panel flattened into the same grey.
#
# App.xaml now names four: WellBrush (recessed, where you type and where keys
# sit), PageBrush (the app behind everything), CardBrush (panels), and
# CardHoverBrush (raised, under the pointer). This stops a forty-first from
# being written by hand.
#
# A tint that means something keeps its own colour: an amber warning or a red
# danger background is not scaffolding, so only near-neutral greys are checked.

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = Split-Path $PSScriptRoot -Parent
$app = Join-Path $projectRoot 'windows\src\ScreenBridge.App'

if (-not (Test-Path -LiteralPath $app)) {
    throw "Surface check cannot find $app"
}

$offenders = [System.Collections.Generic.List[string]]::new()

foreach ($file in Get-ChildItem -LiteralPath $app -Filter *.xaml -Recurse) {
    if ($file.Name -eq 'App.xaml' -or $file.Name -like 'Strings.*') { continue }

    $lines = Get-Content -LiteralPath $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $matches = [regex]::Matches(
            $lines[$i],
            '(?:Background|BorderBrush|Fill)="#(?:FF)?([0-9A-Fa-f]{6})"')
        foreach ($match in $matches) {
            $hex = $match.Groups[1].Value
            $r = [Convert]::ToInt32($hex.Substring(0, 2), 16)
            $g = [Convert]::ToInt32($hex.Substring(2, 2), 16)
            $b = [Convert]::ToInt32($hex.Substring(4, 2), 16)
            $luminance = 0.2126 * $r + 0.7152 * $g + 0.0722 * $b

            # Light colours are foreground or artwork, not surfaces.
            if ($luminance -ge 40) { continue }

            # A saturated tint carries meaning; grey scaffolding does not.
            $saturation = ([Math]::Max($r, [Math]::Max($g, $b)) -
                [Math]::Min($r, [Math]::Min($g, $b)))
            if ($saturation -gt 14 -or $b -lt $r) { continue }

            $offenders.Add(
                ("{0}:{1}  {2}" -f $file.Name, ($i + 1), $lines[$i].Trim()))
        }
    }
}

# Thirteen corner radii did the work of four, with thirty-five of them sharing
# 6, 7 or 8. A pixel of roundness is invisible, so the shape stopped saying
# what a thing was. App.xaml names RadiusControl / RadiusCard / RadiusWindow /
# RadiusPill; a hand-written number is a fourteenth.
foreach ($file in Get-ChildItem -LiteralPath $app -Filter *.xaml -Recurse) {
    if ($file.Name -eq 'App.xaml') { continue }
    $lines = Get-Content -LiteralPath $file.FullName
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match 'CornerRadius="[0-9]') {
            $offenders.Add(
                ("{0}:{1}  {2}" -f $file.Name, ($i + 1), $lines[$i].Trim()))
        }
    }
}

if ($offenders.Count -gt 0) {
    $message = "Hand-written surfaces or radii are back in $($offenders.Count) place(s)." +
        [Environment]::NewLine +
        'Use the surface brushes and radius tokens from App.xaml:' +
        [Environment]::NewLine + '    ' +
        ($offenders -join ([Environment]::NewLine + '    '))
    throw $message
}

Write-Host 'Surfaces: every dark surface comes from the four levels.'
