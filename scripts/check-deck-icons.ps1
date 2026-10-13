[CmdletBinding()]
param()

# Library icons must exist in the shared Windows glyph table and Android renderer.

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = Split-Path $PSScriptRoot -Parent
$app = Join-Path $projectRoot 'windows\src\ScreenBridge.App'
$editor = Join-Path $app 'VirtualDeckEditor.xaml.cs'
$overlay = Join-Path $app 'VirtualDeckOverlayWindow.xaml.cs'
$renderer = Join-Path $app 'VirtualDeckIconRenderer.cs'
$glyphs = Join-Path $app 'VirtualDeckGlyphs.cs'
$android = Join-Path $projectRoot (
    'android\app\src\main\java\com\screenbridge\client\VirtualDeckView.java')

foreach ($file in $editor, $overlay, $renderer, $glyphs, $android) {
    if (-not (Test-Path -LiteralPath $file)) {
        throw "Icon check cannot find $file"
    }
}

$editorText = Get-Content -LiteralPath $editor -Raw

# The library lists: new("<id>", <name>, "<icon>", "<group>" ...)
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
    # Positional, not by keyword: the entry ends with
    # "<icon>", "<group>" and an optional "#colour", and an icon
    # is allowed to share a name with its group.
    $icon = if ($quoted[-1].StartsWith('#')) { $quoted[-3] } else { $quoted[-2] }
    if ($icon -and $icon -notmatch '^#' -and $icon -match '^[a-z0-9-]+$') {
        [void]$wanted.Add($icon)
    }
}

if ($wanted.Count -eq 0) {
    throw 'Icon check found no component icons; the parser needs updating.'
}

# The smart home tiles are built from whatever a scan found rather than written
# into the library above, so the parser cannot see their icons. They need the
# same drawings as everything else, and nothing else would notice if one
# went missing.
foreach ($dynamic in 'smarthome', 'smartplug', 'lightmode', 'pause', 'repeatone', 'power', 'settings', 'heart', 'repeat') {
    [void]$wanted.Add($dynamic)
}

function Get-SwitchNames {
    param([string]$Path, [string]$Signature)

    $text = Get-Content -LiteralPath $Path -Raw
    $at = if ($Signature) { $text.IndexOf($Signature) } else { 0 }
    if ($at -lt 0) { throw "Icon check cannot find $Signature in $Path" }
    $names = [System.Collections.Generic.HashSet[string]]::new()
    # One arm can list several names ("a" or "b" => ...), so take every quoted
    # name to the left of the arrow rather than just the one beside it.
    foreach ($line in ($text.Substring($at) -split "`n")) {
        $arrow = $line.IndexOf('=>')
        if ($arrow -lt 0) { continue }
        foreach ($m in [regex]::Matches(
                $line.Substring(0, $arrow), '"([a-z0-9-]+)"')) {
            [void]$names.Add($m.Groups[1].Value)
        }
    }
    return $names
}

$tables = [ordered]@{
    'shared Windows glyph table' =
        Get-SwitchNames $glyphs 'internal static string For(string icon)'
}

foreach ($consumer in $editor, $overlay, $renderer) {
    if ((Get-Content -LiteralPath $consumer -Raw) -notmatch 'VirtualDeckGlyphs\.For\(') {
        throw "Icon check: $consumer must use the shared Windows glyph table."
    }
}

$androidText = Get-Content -LiteralPath $android -Raw
$androidNames = [System.Collections.Generic.HashSet[string]]::new()
foreach ($m in [regex]::Matches($androidText, 'case "([a-z0-9-]+)":')) {
    [void]$androidNames.Add($m.Groups[1].Value)
}
$tables['Android receiver'] = $androidNames

$missing = @()
foreach ($icon in ($wanted | Sort-Object)) {
    foreach ($table in $tables.Keys) {
        if (-not $tables[$table].Contains($icon)) {
            $missing += "  $icon is missing from the $table"
        }
    }
}

if ($missing.Count -gt 0) {
    throw ("Deck icons are not drawable everywhere:`n" +
        ($missing -join "`n") +
        "`nAdd the icon to every table, or the key falls back to the " +
        'generic shortcut glyph without any error.')
}

Write-Host ("Deck icons: {0} names drawable in all {1} tables." -f
    $wanted.Count, $tables.Count)
