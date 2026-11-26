[CmdletBinding()]
param()

# Deck icons must be one drawing per name, shared by the desktop and the phone.
#
# This check used to compare the two platforms' icon *names* and pass whenever
# both sides knew a name. They did -- and drew completely different pictures,
# because Windows looked up a Segoe Fluent code point and Android ran its own
# hand-written Canvas routine. The deck looked like two different products
# depending on which screen it was on, and this script was green throughout.
#
# So it now checks the thing that was actually wrong: there is one file of
# drawings, both sides read it, neither keeps a table of its own, and every
# name the deck can ask for is in it.

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = Split-Path $PSScriptRoot -Parent
$app = Join-Path $projectRoot 'windows\src\ScreenBridge.App'
$editor = Join-Path $app 'VirtualDeckEditor.xaml.cs'
$overlay = Join-Path $app 'VirtualDeckOverlayWindow.xaml.cs'
$renderer = Join-Path $app 'VirtualDeckIconRenderer.cs'
$glyphs = Join-Path $app 'VirtualDeckGlyphs.cs'
$phone = Join-Path $projectRoot 'mobile\lib\ui\deck.dart'
$phoneGlyphs = Join-Path $projectRoot 'mobile\lib\ui\deck_glyph.dart'
$shared = Join-Path $projectRoot 'assets\deck-icons.json'

foreach ($file in $editor, $overlay, $renderer, $glyphs, $phone, $phoneGlyphs, $shared) {
    if (-not (Test-Path -LiteralPath $file)) {
        throw "Icon check cannot find $file"
    }
}

$drawings = (Get-Content -LiteralPath $shared -Raw | ConvertFrom-Json).icons
$have = [System.Collections.Generic.HashSet[string]]::new()
foreach ($name in $drawings.PSObject.Properties.Name) {
    if (-not $drawings.$name) { throw "Icon check: '$name' has no drawing." }
    [void]$have.Add($name)
}
if ($have.Count -eq 0) { throw 'Icon check found no drawings in assets\deck-icons.json.' }

# Every icon the component library can put on a key.
$editorText = Get-Content -LiteralPath $editor -Raw
$start = $editorText.IndexOf('private void InitializeActionLibrary')
$end = $editorText.IndexOf('private void ApplyActionLibraryFilter')
if ($start -lt 0 -or $end -lt $start) {
    throw 'Icon check cannot locate the component library.'
}
$library = $editorText.Substring($start, $end - $start)

$wanted = [System.Collections.Generic.HashSet[string]]::new()
foreach ($line in $library -split "`n") {
    if ($line -notmatch 'new\(') { continue }
    $quoted = @([regex]::Matches($line, '"([^"]*)"') |
        ForEach-Object { $_.Groups[1].Value })
    if ($quoted.Count -lt 4) { continue }
    $icon = if ($quoted[-1].StartsWith('#')) { $quoted[-3] } else { $quoted[-2] }
    if ($icon -and $icon -notmatch '^#' -and $icon -match '^[a-z0-9-]+$') {
        [void]$wanted.Add($icon)
    }
}

# The smart home tiles are built from whatever a scan found rather than written
# into the library, so the parser cannot see their icons.
foreach ($dynamic in 'smarthome', 'lightbulb', 'aircon', 'fan', 'tv', 'vacuum', 'humidifier', 'lock', 'door', 'temperature', 'switch', 'smartplug', 'lightmode', 'pause', 'repeatone',
    'power', 'settings', 'heart', 'repeat') {
    [void]$wanted.Add($dynamic)
}

$missing = @($wanted | Where-Object { -not $have.Contains($_) } | Sort-Object)
if ($missing.Count -gt 0) {
    throw ("Deck icons with no drawing in assets\deck-icons.json: " +
        ($missing -join ', '))
}

# The icon picker offers every drawing exactly once: a name that only
# aliases another's drawing stays out of it, and nothing drawn is left out.
$pickerStart = $editorText.IndexOf('IconGroups =')
$pickerEnd = $editorText.IndexOf('private void PopulateIconChoices')
if ($pickerStart -lt 0 -or $pickerEnd -lt $pickerStart) {
    throw 'Icon check cannot locate the icon picker groups.'
}
$offered = @([regex]::Matches($editorText.Substring($pickerStart, $pickerEnd - $pickerStart),
        '\("([a-z0-9-]+)", "') | ForEach-Object { $_.Groups[1].Value })
$unknown = @($offered | Where-Object { -not $have.Contains($_) })
if ($unknown.Count -gt 0) { throw ('Icon picker offers icons with no drawing: ' + ($unknown -join ', ')) }
$shown = @{}
foreach ($name in $offered) {
    $drawing = $drawings.$name
    if ($shown.ContainsKey($drawing)) { throw "Icon picker shows one drawing twice: $($shown[$drawing]) and $name" }
    $shown[$drawing] = $name
}
$distinct = @($drawings.PSObject.Properties | ForEach-Object { $_.Value } | Sort-Object -Unique).Count
if ($shown.Count -ne $distinct) {
    throw "Icon picker offers $($shown.Count) drawings of $distinct; every drawing belongs in it once."
}

# Neither side may grow a table of its own again.
$glyphText = Get-Content -LiteralPath $glyphs -Raw
if ($glyphText -notmatch 'deck-icons\.json') {
    throw 'Icon check: VirtualDeckGlyphs must read assets\deck-icons.json.'
}
if ((Get-Content -LiteralPath $phone -Raw) -notmatch 'screenbridge_assets/deck-icons\.json') {
    throw 'Icon check: the phone deck must read assets\deck-icons.json.'
}
foreach ($platform in @(
        @{ Path = $glyphs; Pattern = '"\\u[0-9A-Fa-f]{4}"'; What = 'font code points' },
        @{ Path = $phoneGlyphs; Pattern = "(?m)^\s+case '[a-z0-9-]+':\s*$"; What = 'per-icon drawing arms' })) {
    $text = Get-Content -LiteralPath $platform.Path -Raw
    $found = [regex]::Matches($text, $platform.Pattern).Count
    if ($found -gt 0) {
        throw ("Icon check: {0} still has {1} {2}; the drawings come from " +
            "assets\deck-icons.json now." -f
            (Split-Path $platform.Path -Leaf), $found, $platform.What)
    }
}
if ((Get-Content -LiteralPath $renderer -Raw) -match 'Segoe Fluent Icons') {
    throw 'Icon check: the deck icon renderer must not draw from a font.'
}
foreach ($consumer in $editor, $overlay, $renderer) {
    if ((Get-Content -LiteralPath $consumer -Raw) -notmatch 'VirtualDeckGlyphs\.') {
        throw "Icon check: $consumer must use the shared drawings."
    }
}

# The phone has to be given the file, not just told about it.
$assetPackage = Get-Content -LiteralPath (Join-Path $projectRoot 'assets\pubspec.yaml') -Raw
$receiver = Get-Content -LiteralPath (Join-Path $projectRoot 'mobile\pubspec.yaml') -Raw
if ($assetPackage -notmatch '(?m)^\s+- deck-icons\.json' -or $receiver -notmatch 'screenbridge_assets:') {
    throw 'Icon check: the phone build must carry assets\deck-icons.json.'
}
$csproj = Get-Content -LiteralPath (Join-Path $app 'ScreenBridge.App.csproj') -Raw
if ($csproj -notmatch 'deck-icons\.json') {
    throw 'Icon check: the desktop build must embed assets\deck-icons.json.'
}

Write-Output ("Deck icons: {0} drawings, one set, read by both platforms." -f $have.Count)
