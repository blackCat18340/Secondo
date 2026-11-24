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

    function Add-BuildPath([string]$Path) {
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
        'mobile\build',
        'mobile\android\.gradle',
        'mobile\android\.kotlin',
        'rust\screenbridge-spotify\target',
        'windows\driver\x64',
        'windows\driver\ScreenBridgeIdd\x64',
        'windows\driver\ScreenBridgeInput\x64',
        'windows\native\ScreenBridge.Capture\x64',
        'windows\native\ScreenBridge.Native\x64',
        'windows\native\ScreenBridge.MicApo\x64',
        'artifacts\.build',
        'artifacts\ScreenBridge',
        'artifacts\ScreenBridge-installer-payload',
        'artifacts\acceptance',
        'artifacts\ui\spotify-api-budget'
    ) | ForEach-Object { Add-BuildPath (Join-Path $root $_) }

    foreach ($tree in @('windows\src', 'windows\tests')) {
        $treePath = Join-Path $root $tree
        if (-not (Test-Path -LiteralPath $treePath)) { continue }
        Get-ChildItem -LiteralPath $treePath -Directory -Recurse -Force |
            Where-Object { $_.Name -in @('bin', 'obj') } |
            ForEach-Object { Add-BuildPath $_.FullName }
        Get-ChildItem -LiteralPath $treePath -File -Recurse -Force `
            -Filter '*_wpftmp.csproj' |
            ForEach-Object { Add-BuildPath $_.FullName }
    }

    foreach ($nativeProject in @(
            'windows\native\ScreenBridge.Capture',
            'windows\native\ScreenBridge.Native',
            'windows\native\ScreenBridge.MicApo')) {
        $nativePath = Join-Path $root $nativeProject
        if (-not (Test-Path -LiteralPath $nativePath)) { continue }
        Get-ChildItem -LiteralPath $nativePath -Directory -Force |
            Where-Object { $_.Name -in @('bin', 'obj') -or $_.Name -like 'ScreenBr.*' } |
            ForEach-Object { Add-BuildPath $_.FullName }
    }

    foreach ($path in $AdditionalPaths) {
        Add-BuildPath $path
    }

    # Preflight every target before removing any: neither a target nor an
    # ancestor or descendant junction may redirect cleanup outside this tree.
    foreach ($path in $targets) {
        $segment = $path
        while ($segment -ne $root) {
            if (Test-Path -LiteralPath $segment) {
                $item = Get-Item -LiteralPath $segment -Force
                if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                    throw "Build cleanup does not follow reparse points: $segment"
                }
            }
            $segment = [IO.Path]::GetDirectoryName($segment)
        }
        if (Test-Path -LiteralPath $path -PathType Container) {
            $link = Get-ChildItem -LiteralPath $path -Recurse -Force |
                Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 } |
                Select-Object -First 1
            if ($null -ne $link) {
                throw "Build cleanup does not follow reparse points: $($link.FullName)"
            }
        }
    }

    $removed = 0
    foreach ($path in @($targets) | Sort-Object Length -Descending) {
        if (-not (Test-Path -LiteralPath $path)) { continue }
        try {
            Remove-Item -LiteralPath $path -Recurse -Force -ErrorAction Stop
        }
        catch {
            # PowerShell 5.1 gives up past MAX_PATH, which Gradle's dex
            # intermediates under mobile\build reach; the \\?\ form does not.
            [IO.Directory]::Delete('\\?\' + $path, $true)
        }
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
    Write-Host "Cleaned $removed build-intermediate paths."
}
