# Shared by packaging, acceptance, and installation. No writes on import.
Set-StrictMode -Version Latest

function Get-ScreenBridgeSourceFingerprint([string]$Root) {
    $names = @(& git -C $Root ls-files --cached --others --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate source files.' }
    $lines = foreach ($name in ($names | Sort-Object -Unique)) {
        if ($name -match '^(artifacts|\.agents|\.claude|\.codex|err|err2|vid)/' -or
            $name -notmatch '\.(cs|csproj|props|targets|java|kts|gradle|properties|xaml|xml|resx|manifest|c|cc|cpp|cxx|h|hpp|vcxproj|sln|ps1|iss|md|txt|inf|rc|json|config|yaml|yml|toml|html|css|js|ts|svg|ico|png|gif|jpg|jpeg|webp|ttf|otf|woff|woff2|dll|lib|jar|zip)$') { continue }
        if ($name -match '\.(png|gif|jpg|jpeg|webp)$' -and $name -notmatch '^(windows|android)/') { continue }
        $file = Join-Path $Root $name
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            $name + ':' + (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        }
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join "`n"))))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function Assert-ScreenBridgeRuntimes([string]$Package) {
    foreach ($program in @(
        @{ Directory='app'; Name='ScreenBridge.App' },
        @{ Directory='app/host'; Name='ScreenBridge.Host' },
        @{ Directory='app/display-agent'; Name='ScreenBridge.DisplayAgent' },
        @{ Directory='app/monitor-agent'; Name='ScreenBridge.MonitorAgent' }
    )) {
        $dir = Join-Path $Package $program.Directory
        foreach ($file in @(($program.Name + '.exe'), 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll')) {
            if (-not (Test-Path -LiteralPath (Join-Path $dir $file) -PathType Leaf)) {
                throw "Missing self-contained runtime: $($program.Directory)/$file"
            }
        }
        $config = Get-Content -LiteralPath (Join-Path $dir ($program.Name + '.runtimeconfig.json')) -Raw -Encoding utf8 | ConvertFrom-Json
        if (-not $config.runtimeOptions.PSObject.Properties['includedFrameworks'] -or
            @($config.runtimeOptions.includedFrameworks).Count -eq 0 -or
            $config.runtimeOptions.PSObject.Properties['framework'] -or
            $config.runtimeOptions.PSObject.Properties['frameworks']) {
            throw "External .NET dependency: $($program.Name)"
        }
    }
}

function Get-ScreenBridgeBuildId([string]$Version, [string]$SourceFingerprint, $Files) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(
        "$Version`n$SourceFingerprint`n" + (($Files | ForEach-Object { $_.Path + ':' + $_.Sha256 }) -join "`n"))))).Replace('-', '') }
    finally { $sha.Dispose() }
}

function New-ScreenBridgePackageManifest([string]$Package, [string]$Version, [string]$SourceFingerprint, [int]$AndroidVersionCode) {
    $root = [IO.Path]::GetFullPath($Package).TrimEnd('\', '/')
    Assert-ScreenBridgeRuntimes $root
    $files = @(Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object {
        $_.Name -ne 'package-manifest.json'
    } | Sort-Object FullName | ForEach-Object {
        [ordered]@{
            Path=$_.FullName.Substring($root.Length + 1).Replace('\', '/')
            Bytes=$_.Length
            Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            OptionalGroup=if ($_.FullName.StartsWith((Join-Path $root 'vb-cable') + '\', [StringComparison]::OrdinalIgnoreCase)) { 'vbcable' } else { '' }
        }
    })
    $buildId = Get-ScreenBridgeBuildId $Version $SourceFingerprint $files
    $manifest = [ordered]@{ Schema=1; BuildId=$buildId; Version=$Version; SourceFingerprint=$SourceFingerprint;
        AndroidVersionCode=$AndroidVersionCode; BuiltAt=[DateTimeOffset]::UtcNow.ToString('o'); Files=$files }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $root 'package-manifest.json') -Encoding utf8
    return $manifest
}

function Test-ScreenBridgePackageManifest([string]$Package, [string]$ExpectedManifest, [switch]$Installed) {
    $root = [IO.Path]::GetFullPath($Package).TrimEnd('\', '/')
    $manifest = Get-Content -LiteralPath $ExpectedManifest -Raw -Encoding utf8 | ConvertFrom-Json
    if ($manifest.Schema -ne 1 -or $manifest.BuildId -notmatch '^[A-F0-9]{64}$') { throw 'Invalid package manifest.' }
    if ($manifest.SourceFingerprint -notmatch '^[A-F0-9]{64}$' -or $manifest.Files.Count -eq 0 -or
        (Get-ScreenBridgeBuildId $manifest.Version $manifest.SourceFingerprint $manifest.Files) -ne $manifest.BuildId) {
        throw 'Package identity does not match its manifest contents.'
    }
    $problems = [Collections.Generic.List[string]]::new()
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.Files) {
        if ($entry.Sha256 -notmatch '^[A-F0-9]{64}$' -or $entry.Bytes -lt 0 -or
            $entry.OptionalGroup -notin @('', 'vbcable') -or
            $entry.OptionalGroup -eq 'vbcable' -and $entry.Path -notmatch '^vb-cable/') { throw 'Invalid manifest entry.' }
        $file = [IO.Path]::GetFullPath((Join-Path $root $entry.Path))
        if (-not $file.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) -or -not $seen.Add($entry.Path)) {
            throw 'Manifest contains an unsafe or duplicate path.'
        }
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            if (-not ($Installed -and $entry.OptionalGroup -eq 'vbcable')) { $problems.Add("Missing: $($entry.Path)") }
        }
        elseif ((Get-Item -LiteralPath $file).Length -ne $entry.Bytes -or
            (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $entry.Sha256) {
            $problems.Add("Different: $($entry.Path)")
        }
    }
    if (-not $Installed) {
        foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File) {
            $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
            if ($relative -ne 'package-manifest.json' -and -not $seen.Contains($relative)) { $problems.Add("Unlisted: $relative") }
        }
    }
    else {
        # Setup's uninstaller and driver-install logs live at the root; app
        # executables and dependencies must not include unlisted old files.
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root 'app') -Recurse -File) {
            $relative = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
            if (-not $seen.Contains($relative) -and $file.Extension -ne '.pdb') { $problems.Add("Unlisted app file: $relative") }
        }
    }
    Assert-ScreenBridgeRuntimes $root
    if ($problems.Count -gt 0) { throw ($problems -join "`n") }
    return $manifest
}
