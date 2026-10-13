[CmdletBinding()]
param()

# The interface had grown twenty font sizes: 9.5, 10, 10.5, 11, 11.5, 12, 12.5,
# 13, 13.5 and up. Half a pixel is invisible, so nothing read as larger or
# smaller than anything else and every screen flattened into one grey texture.
# App.xaml now defines five, far enough apart to be unmistakable.
#
# Nothing stops the next hand-picked number from creeping back in, and each one
# on its own looks harmless. This turns it into a build error.

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = Split-Path $PSScriptRoot -Parent
$app = Join-Path $projectRoot 'windows\src\ScreenBridge.App'

if (-not (Test-Path -LiteralPath $app)) {
    throw "Type scale check cannot find $app"
}

# These files draw the phone's own surfaces — the deck keys and the media
# panel — at device pixel sizes. Those are not this screen's text and do not
# belong on this screen's scale.
$deviceSurfaces = @(
    'VirtualDeckDisplayKey.cs',
    'VirtualDeckDialFace.cs',
    'VirtualDeckIconRenderer.cs',
    'VirtualDeckMonitorView.cs',
    'VirtualDeckOverlayWindow.xaml.cs',
    'MediaLayoutEditor.Library.cs',
    'MediaLayoutEditor.Monitor.cs',
    'MediaLayoutEditor.Inspector.cs',
    'MediaLayoutEditor.Alignment.cs',
    'MediaLayoutEditor.Thresholds.cs',
    'MediaLayoutEditor.xaml.cs'
)

$offenders = [System.Collections.Generic.List[string]]::new()

function Test-File {
    param([string]$Path, [string]$Pattern)

    $name = Split-Path $Path -Leaf
    if ($deviceSurfaces -contains $name) { return }

    $lines = Get-Content -LiteralPath $Path
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line -notmatch $Pattern) { continue }

        # A glyph is sized to fill its box, not to sit on a text scale, so a
        # size near a Segoe Fluent Icons font family is left alone.
        $from = [Math]::Max(0, $i - 4)
        $to = [Math]::Min($lines.Count - 1, $i + 4)
        $near = $lines[$from..$to] -join "`n"
        if ($near -match 'Segoe Fluent Icons') { continue }

        $offenders.Add(("{0}:{1}  {2}" -f $name, ($i + 1), $line.Trim()))
    }
}

# Two spellings, and the first version of this check only knew one. Styles say
# <Setter Property="FontSize" Value="15"/>, which the attribute pattern never
# matched, so App.xaml alone hid eleven hand-picked sizes behind a passing
# check. App.xaml is included now: it defines the styles every control
# inherits, so a number there reaches the whole interface.
$xamlPatterns = @(
    'FontSize="[0-9]',
    'Property="FontSize" Value="[0-9]'
)

foreach ($file in Get-ChildItem -LiteralPath $app -Filter *.xaml -Recurse) {
    if ($file.Name -like 'Strings.*') { continue }
    foreach ($pattern in $xamlPatterns) {
        Test-File -Path $file.FullName -Pattern $pattern
    }
}

foreach ($file in Get-ChildItem -LiteralPath $app -Filter *.cs -Recurse) {
    if ($file.FullName -match '\\(bin|obj)\\') { continue }
    Test-File -Path $file.FullName -Pattern 'FontSize = [0-9]'
}

if ($offenders.Count -gt 0) {
    $message = "Hand-picked font sizes are back in $($offenders.Count) place(s)." +
        [Environment]::NewLine +
        "Use the scale in App.xaml (TextCaption / TextBody / TextSubhead /" +
        " TextTitle / TextDisplay), or TextScale from code:" +
        [Environment]::NewLine + '    ' +
        ($offenders -join ([Environment]::NewLine + '    '))
    throw $message
}

Write-Host 'Type scale: every text size comes from the scale.'
