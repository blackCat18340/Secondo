Set-StrictMode -Version Latest

function Remove-ScreenBridgeBuildIntermediates {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)]
        [string]$ProjectRoot,
        [string[]]$AdditionalPaths = @()
    )

    $root = [IO.Path]::GetFullPath($ProjectRoot).TrimEnd(
        [IO.Path]::DirectorySeparatorChar,
        [IO.Path]::AltDirectorySeparatorChar)
    $rootPrefix = $root + [IO.Path]::DirectorySeparatorChar
    $targets = [Collections.Generic.HashSet[string]]::new(
        [StringComparer]::OrdinalIgnoreCase)

    function Add-BuildDirectory([string]$Path) {
        if ([string]::IsNullOrWhiteSpace($Path)) { return }
        $fullPath = [IO.Path]::GetFullPath($Path).TrimEnd(
            [IO.Path]::DirectorySeparatorChar,
            [IO.Path]::AltDirectorySeparatorChar)
        if (-not $fullPath.StartsWith(
                $rootPrefix,
                [StringComparison]::OrdinalIgnoreCase)) {
            throw "Build cleanup path must stay inside $root"
        }
        if ($fullPath -eq $root) {
            throw 'Refusing to clean the project root.'
        }
        [void]$targets.Add($fullPath)
    }

    @(
        'android\.gradle',
        'android\app\build',
        'android\build',
        'rust\screenbridge-spotify\target',
        'windows\driver\x64',
        'windows\driver\ScreenBridgeIdd\x64',
        'windows\driver\ScreenBridgeInput\x64',
        'windows\driver\ScreenBridgeAudio\x64',
        'windows\native\ScreenBridge.Capture\x64',
        'windows\native\ScreenBridge.Native\x64',
        'artifacts\.build',
        'artifacts\ScreenBridge',
        'artifacts\ScreenBridge-installer-payload',
        'artifacts\acceptance',
        'artifacts\ui\spotify-api-budget'
    ) | ForEach-Object { Add-BuildDirectory (Join-Path $root $_) }

    foreach ($tree in @('windows\src', 'windows\tests')) {
        $treePath = Join-Path $root $tree
        if (-not (Test-Path -LiteralPath $treePath)) { continue }
        Get-ChildItem -LiteralPath $treePath -Directory -Recurse -Force |
            Where-Object { $_.Name -in @('bin', 'obj') } |
            ForEach-Object { Add-BuildDirectory $_.FullName }
    }

    foreach ($nativeProject in @(
            'windows\native\ScreenBridge.Capture',
            'windows\native\ScreenBridge.Native')) {
        $nativePath = Join-Path $root $nativeProject
        if (-not (Test-Path -LiteralPath $nativePath)) { continue }
        Get-ChildItem -LiteralPath $nativePath -Directory -Force |
            Where-Object { $_.Name -like 'ScreenBr.*' } |
            ForEach-Object { Add-BuildDirectory $_.FullName }
    }

    foreach ($path in $AdditionalPaths) {
        Add-BuildDirectory $path
    }

    $removed = 0
    foreach ($path in @($targets) | Sort-Object Length -Descending) {
        if (-not (Test-Path -LiteralPath $path)) { continue }
        Remove-Item -LiteralPath $path -Recurse -Force
        $removed++
    }
    foreach ($emptyParent in @(
            (Join-Path $root 'artifacts\ui'),
            (Join-Path $root 'artifacts\.build'))) {
        if ((Test-Path -LiteralPath $emptyParent) -and
            -not (Get-ChildItem -LiteralPath $emptyParent -Force)) {
            Remove-Item -LiteralPath $emptyParent -Force
        }
    }
    Write-Host "Cleaned $removed build-intermediate directories."
}
