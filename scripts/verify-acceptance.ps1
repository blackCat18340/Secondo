[CmdletBinding()]
param(
    [string]$Package = '',
    [string]$Installer = '',
    [string]$Installed = '',
    [string]$LiveEvidence = '',
    [string]$OutputDirectory = '',
    [switch]$RequireComplete
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'delivery-integrity.ps1')
$projectRoot = Split-Path $PSScriptRoot -Parent
$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $artifactsRoot ('acceptance/' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')) }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (-not $output.StartsWith($artifactsRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Acceptance output must be inside artifacts.' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
$fingerprint = Get-ScreenBridgeSourceFingerprint $projectRoot
$checks = [Collections.Generic.List[object]]::new()
function Add-Result($Name, $Status, $Scope, $Evidence) {
    $checks.Add([ordered]@{ Name=$Name; Status=$Status; Scope=$Scope; Evidence=$Evidence })
    Write-Host "$Status : $Name"
}
function Invoke-Check($Name, $Scope, [scriptblock]$Work) {
    try { $evidence = & $Work; Add-Result $Name 'Pass' $Scope ($evidence -join "`n") }
    catch { Add-Result $Name $(if ($_.Exception.Message.StartsWith('BLOCKED:')) { 'Blocked' } else { 'Fail' }) $Scope $_.Exception.Message }
}
Invoke-Check 'Delivery integrity negative cases' 'synthetic package; no application/runtime execution' {
    & (Join-Path $PSScriptRoot 'test-delivery-integrity.ps1')
}
foreach ($project in @('ScreenBridge.SpotifyCheck', 'ScreenBridge.DeckPreview', 'ScreenBridge.DisplayCheck', 'ScreenBridge.AudioCheck')) {
    Invoke-Check "Build $project" 'build' {
        $projectPath = Join-Path $projectRoot "windows/tests/$project/$project.csproj"
        & dotnet restore $projectPath --ignore-failed-sources -m:1 -nr:false -p:NuGetAudit=false -p:RestoreIgnoreFailedSources=true
        if ($LASTEXITCODE -ne 0) { throw "Restore failed: $project" }
        & dotnet build $projectPath -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }
}
Invoke-Check 'Display topology preservation' 'synthetic CCD configurations; no monitor changes' {
    $logPath = Join-Path $output 'display-topology.txt'
    $results = @(& dotnet (Join-Path $projectRoot 'windows/tests/ScreenBridge.DisplayCheck/bin/Release/net10.0/ScreenBridge.DisplayCheck.dll'))
    $code = $LASTEXITCODE
    $results | Out-File -LiteralPath $logPath -Encoding utf8
    if ($code -ne 0 -or @($results | Where-Object { $_ -match '^PASS ' }).Count -eq 0) {
        throw "Display topology checks failed; see $logPath"
    }
    $results[-1]
}
Invoke-Check 'Soundboard routing and microphone lifecycle' 'fake audio buses; no real playback or microphone capture' {
    $logPath = Join-Path $output 'soundboard.txt'
    $results = @(& dotnet (Join-Path $projectRoot 'windows/tests/ScreenBridge.AudioCheck/bin/Release/net10.0-windows/ScreenBridge.AudioCheck.dll'))
    $code = $LASTEXITCODE
    $results | Out-File -LiteralPath $logPath -Encoding utf8
    if ($code -ne 0 -or @($results | Where-Object { $_ -match '^PASS:' }).Count -eq 0) {
        throw "Soundboard routing checks failed; see $logPath"
    }
    $results[-1]
}
Invoke-Check 'Windows offline contracts' 'fake-providers; no real Spotify account' {
    $reportPath = Join-Path $output 'windows.json'
    & dotnet (Join-Path $projectRoot 'windows/tests/ScreenBridge.SpotifyCheck/bin/Release/net10.0-windows/ScreenBridge.SpotifyCheck.dll') --report $reportPath |
        Out-File -LiteralPath (Join-Path $output 'windows.txt') -Encoding utf8
    if ($LASTEXITCODE -notin @(0, 2)) { throw "Windows contracts failed; see $reportPath" }
    $result = Get-Content -LiteralPath $reportPath -Raw -Encoding utf8 | ConvertFrom-Json
    if ($result.Failures -ne 0 -or $result.Checks -le 0) { throw 'Offline test report is empty or failed.' }
    if ($result.Blocked -gt 0) { Add-Result 'Broker cross-process integration' 'Blocked' 'named-pipe IPC' ("$($result.Blocked) checks; see windows.txt") }
    "$($result.Checks) assertions passed. Scope: $($result.Scope)"
}
Invoke-Check 'Windows native media integration' 'real Windows media manager; read-only; no playback commands' {
    $reportPath = Join-Path $output 'native-media.json'
    $probeOutput = @(& dotnet (Join-Path $projectRoot 'windows/tests/ScreenBridge.SpotifyCheck/bin/Release/net10.0-windows/ScreenBridge.SpotifyCheck.dll') --native-media-check $reportPath)
    $probeCode = $LASTEXITCODE
    $probeOutput | Out-File -LiteralPath (Join-Path $output 'native-media.txt') -Encoding utf8
    if (-not (Test-Path -LiteralPath $reportPath)) { throw 'Native media check produced no report.' }
    $probe = Get-Content -LiteralPath $reportPath -Raw -Encoding utf8 | ConvertFrom-Json
    if ($probeCode -eq 2 -and $probe.Status -eq 'Blocked') { throw "BLOCKED: $($probe.Detail) HRESULT $($probe.HResult); see native-media.json" }
    if ($probeCode -ne 0 -or $probe.Status -ne 'Pass') { throw "Native media check failed: $($probe.Detail) HRESULT $($probe.HResult)" }
    $probeOutput
}
foreach ($scenario in @('spotify-follow', 'spotify-seek', 'state-contract', 'spotify-clicks', 'spotify-responsive', 'playlist-controls', 'en-playlist-controls', 'layout-panel-ui', 'en-layout-panel-ui', 'header-toolbar-ui', 'en-header-toolbar-ui', 'transfers', 'footer-actions', 'en-footer-actions', 'zoom-clipping', 'editor-shell', 'en-editor-shell', 'session-resume', 'deck-transport')) {
    $scope = switch ($scenario) {
        'spotify-clicks' { 'real WPF and native pointer; fake playback' }
        'transfers' { 'ZIP/filesystem/merge contracts; isolated fixtures' }
        { $_ -in @('footer-actions', 'en-footer-actions') } { 'real WPF/native file dialogs; isolated component and plugin stores; no third-party plugin execution' }
        default { 'real WPF; scripted handlers and fake playback' }
    }
    Invoke-Check "Desktop $scenario" $scope {
        $renderOutput = Join-Path $output $scenario
        & dotnet (Join-Path $projectRoot 'windows/tests/ScreenBridge.DeckPreview/bin/Release/net10.0-windows/ScreenBridge.DeckPreview.dll') $renderOutput $scenario |
            Out-File -LiteralPath (Join-Path $output ($scenario + '.txt')) -Encoding utf8
        if ($LASTEXITCODE -eq 2) { throw "BLOCKED: native pointer could not reach the WPF window; see $scenario/result.txt" }
        if ($LASTEXITCODE -ne 0) { throw "WPF fixture failed: $scenario" }
        $resultFile = Join-Path $renderOutput 'result.txt'
        if (Test-Path -LiteralPath $resultFile) {
            $results = @(Get-Content -LiteralPath $resultFile -Encoding utf8)
            if (@($results | Where-Object { $_ -match '^PASS\b' }).Count -eq 0 -or
                @($results | Where-Object { $_ -notmatch '^(PASS|INFO)\b' }).Count -gt 0) { throw "Incomplete WPF result: $scenario" }
        }
        else {
            # Some scenarios report only on the console, between file listings.
            $results = @(Get-Content -LiteralPath (Join-Path $output ($scenario + '.txt')) -Encoding utf8)
            if (@($results | Where-Object { $_ -match '\bPASS\b' }).Count -eq 0 -or
                @($results | Where-Object { $_ -match '\bFAIL\b' }).Count -gt 0) { throw "Incomplete WPF result: $scenario" }
        }
        $results
    }
}
Invoke-Check 'Receiver unit contracts' 'Flutter test VM; no physical receiver' {
    $env:PUB_CACHE = Join-Path $projectRoot '.tools/pub-cache'
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Push-Location (Join-Path $projectRoot 'mobile')
    try {
        $results = @(& (Join-Path $projectRoot '.tools/flutter/bin/flutter.bat') test --reporter expanded 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally { Pop-Location; $ErrorActionPreference = $previousPreference }
    $results | Out-File -LiteralPath (Join-Path $output 'receiver.txt') -Encoding utf8
    $summary = @($results | Where-Object { $_ -match '\+(\d+): All tests passed!' })[-1]
    if ($code -ne 0 -or -not $summary -or $summary -match '~\d') { throw 'Receiver tests failed or were skipped; see receiver.txt' }
    "$([regex]::Match($summary, '\+(\d+):').Groups[1].Value) tests passed. No Android hardware claim."
}
$buildId = ''
if ($Package) {
    Invoke-Check 'Package integrity' 'all packaged bytes and the private .NET runtime' {
        $manifest = Test-ScreenBridgePackageManifest $Package (Join-Path $Package 'package-manifest.json')
        if ($manifest.SourceFingerprint -ne $fingerprint) { throw 'Package was built from different source.' }
        $script:buildId = $manifest.BuildId
        "Build $($manifest.BuildId), $($manifest.Files.Count) files"
    }
} else { Add-Result 'Package integrity' 'NotRun' 'package' 'No package supplied.' }
if ($Installer -and $Package) {
    Invoke-Check 'Installer binding' 'installer hash and payload receipt' {
        $receipt = Get-Content -LiteralPath ($Installer + '.json') -Raw -Encoding utf8 | ConvertFrom-Json
        if ($receipt.BuildId -ne $buildId -or $receipt.Sha256 -ne (Get-FileHash -LiteralPath $Installer -Algorithm SHA256).Hash -or
            $receipt.PackageManifestSha256 -ne (Get-FileHash -LiteralPath (Join-Path $Package 'package-manifest.json') -Algorithm SHA256).Hash) { throw 'Installer does not match the verified package.' }
        $receipt.BuildId
    }
} else { Add-Result 'Installer binding' 'NotRun' 'installer' 'No installer/package pair supplied.' }
if ($Installed -and $Package) {
    Invoke-Check 'Installed Windows build' 'read-only byte comparison; no installation performed' {
        if ((Get-FileHash -LiteralPath (Join-Path $Installed 'package-manifest.json') -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $Package 'package-manifest.json') -Algorithm SHA256).Hash) { throw 'Installed manifest differs.' }
        (Test-ScreenBridgePackageManifest $Installed (Join-Path $Package 'package-manifest.json') -Installed).BuildId
    }
} else { Add-Result 'Installed Windows build' 'NotRun' 'installed application' 'Installation has not been verified.' }
$live = $null
if ($LiveEvidence) {
    Invoke-Check 'Live evidence identity' 'evidence validation' {
        $script:live = Get-Content -LiteralPath $LiveEvidence -Raw -Encoding utf8 | ConvertFrom-Json
        if ($live.Schema -ne 1 -or $live.RunType -ne 'live' -or -not $buildId -or
            $live.BuildId -ne $buildId -or $live.SourceFingerprint -ne $fingerprint) { throw 'Live evidence is not bound to this build.' }
        foreach ($entry in $live.Cases) {
            $file = [IO.Path]::GetFullPath((Join-Path $projectRoot $entry.EvidencePath))
            if (-not $file.StartsWith($artifactsRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or
                $entry.Sha256 -ne (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash) { throw 'Live evidence file is missing or has changed.' }
        }
        $live.BuildId
    }
}
foreach ($group in @(
    @{ Name='Android live render and transport'; Scope='physical receiver'; Cases=@('android-render', 'usb-transport', 'wifi-transport', 'reconnect-state') },
    @{ Name='Live Spotify synchronization and cloud controls'; Scope='real account; desktop and Android'; Cases=@('playpause', 'repeat-modes', 'seek', 'playlist-switch', 'track-selection', 'artwork-retention', 'cooldown-recovery', 'end-to-end-latency') },
    @{ Name='Other app feature acceptance'; Scope='real applications and hardware'; Cases=@('display', 'touchpad', 'media-panel', 'obs', 'smart-home', 'soundboard', 'plugins') }
)) {
    $selected = @()
    if ($null -ne $live) { $selected = @($live.Cases | Where-Object { $_.Group -eq $group.Name }) }
    if ($group.Cases.Count -ne $selected.Count -or @($group.Cases | Where-Object { $_ -notin $selected.Id }).Count -gt 0) {
        Add-Result $group.Name 'NotRun' $group.Scope 'Required live evidence is missing; fixtures cannot satisfy this stage.'
    }
    elseif (@($selected | Where-Object { $_.Status -notin @('Pass', 'Fail', 'Blocked', 'NotRun') }).Count -gt 0) {
        Add-Result $group.Name 'Fail' $group.Scope 'Invalid live test status.'
    }
    else {
        $status = if (@($selected | Where-Object Status -eq 'Fail').Count) { 'Fail' }
            elseif (@($selected | Where-Object Status -eq 'Blocked').Count) { 'Blocked' }
            elseif (@($selected | Where-Object Status -eq 'NotRun').Count) { 'NotRun' } else { 'Pass' }
        Add-Result $group.Name $status $group.Scope ($selected | ConvertTo-Json -Depth 4 -Compress)
    }
}
Invoke-Check 'Source stayed unchanged' 'source/content identity' {
    if ((Get-ScreenBridgeSourceFingerprint $projectRoot) -ne $fingerprint) { throw 'Source changed during acceptance.' }
    $fingerprint
}
$complete = @($checks | Where-Object { $_.Status -ne 'Pass' }).Count -eq 0
$report = [ordered]@{ Schema=1; SourceFingerprint=$fingerprint; BuildId=$buildId;
    CompletedAt=[DateTimeOffset]::UtcNow.ToString('o'); AcceptanceComplete=$complete; Checks=$checks.ToArray() }
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $output 'report.json') -Encoding utf8
Write-Host "AcceptanceComplete: $complete"
Write-Host "Report: $(Join-Path $output 'report.json')"
if (@($checks | Where-Object { $_.Status -eq 'Fail' }).Count -gt 0) { exit 1 }
if ($RequireComplete -and -not $complete) { exit 2 }
exit 0
