# Shared by packaging, acceptance, and installation. No writes on import.
Set-StrictMode -Version Latest

function Get-ScreenBridgeSourceFingerprint([string]$Root) {
    $names = @(& git -C $Root ls-files --cached --others --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate source files.' }
    $lines = foreach ($name in ($names | Sort-Object -Unique)) {
        if ($name -match '^(artifacts|\.agents|\.claude|\.codex|err|err2|vid)/' -or
            $name -notmatch '\.(cs|csproj|props|targets|java|kt|kts|gradle|properties|dart|swift|pbxproj|plist|xcconfig|xcscheme|lock|xaml|xml|resx|manifest|c|cc|cpp|cxx|h|hpp|vcxproj|sln|ps1|iss|md|txt|inf|rc|json|config|yaml|yml|toml|html|css|js|ts|svg|ico|png|gif|jpg|jpeg|webp|ttf|otf|woff|woff2|dll|lib|jar|zip)$') { continue }
        if ($name -match '\.(png|gif|jpg|jpeg|webp)$' -and $name -notmatch '^(windows|mobile)/' -and $name -ne 'assets/screenbridge.png') { continue }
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
    # The five programs share one private .NET in app/dotnet, found relative
    # to each launcher, so nothing leans on a .NET install on the machine.
    # Each framework a program names must be there at its version or later,
    # and no program may carry a runtime of its own: a launcher that finds
    # hostfxr.dll beside it runs that one instead.
    $dotnet = Join-Path $Package 'app/dotnet'
    if (-not (Get-ChildItem -LiteralPath (Join-Path $dotnet 'host/fxr') -Filter 'hostfxr.dll' -Recurse -File -ErrorAction SilentlyContinue)) {
        throw 'Missing private .NET runtime: app/dotnet/host/fxr'
    }
    foreach ($program in @(
        @{ Directory='app'; Name='ScreenBridge.App' },
        @{ Directory='app/host'; Name='ScreenBridge.Host' },
        @{ Directory='app/display-agent'; Name='ScreenBridge.DisplayAgent' },
        @{ Directory='app/monitor-agent'; Name='ScreenBridge.MonitorAgent' },
        @{ Directory='app/audio-agent'; Name='ScreenBridge.AudioAgent' }
    )) {
        $dir = Join-Path $Package $program.Directory
        if (-not (Test-Path -LiteralPath (Join-Path $dir ($program.Name + '.exe')) -PathType Leaf)) {
            throw "Missing program: $($program.Directory)/$($program.Name).exe"
        }
        if (Test-Path -LiteralPath (Join-Path $dir 'hostfxr.dll')) {
            throw "Program carries a runtime of its own: $($program.Directory)"
        }
        $config = Get-Content -LiteralPath (Join-Path $dir ($program.Name + '.runtimeconfig.json')) -Raw -Encoding utf8 | ConvertFrom-Json
        $frameworks = @(if ($config.runtimeOptions.PSObject.Properties['frameworks']) { $config.runtimeOptions.frameworks }
            elseif ($config.runtimeOptions.PSObject.Properties['framework']) { $config.runtimeOptions.framework })
        if ($frameworks.Count -eq 0) { throw "No .NET framework named: $($program.Name)" }
        foreach ($framework in $frameworks) {
            $wanted = [version]$framework.version
            $present = @(Get-ChildItem -LiteralPath (Join-Path $dotnet "shared/$($framework.name)") -Directory -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' -and ([version]$_.Name).Major -eq $wanted.Major -and [version]$_.Name -ge $wanted })
            if ($present.Count -eq 0) {
                throw "Private .NET lacks $($framework.name) $($framework.version) for $($program.Name)"
            }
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
            OptionalGroup=''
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
            $entry.OptionalGroup -ne '') { throw 'Invalid manifest entry.' }
        $file = [IO.Path]::GetFullPath((Join-Path $root $entry.Path))
        if (-not $file.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) -or -not $seen.Add($entry.Path)) {
            throw 'Manifest contains an unsafe or duplicate path.'
        }
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
            $problems.Add("Missing: $($entry.Path)")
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
