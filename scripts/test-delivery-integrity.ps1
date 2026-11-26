[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'delivery-integrity.ps1')
. (Join-Path $PSScriptRoot 'build-cleanup.ps1')
$projectRoot = Split-Path $PSScriptRoot -Parent
$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))
$fixture = [IO.Path]::GetFullPath((Join-Path $artifactsRoot ('acceptance/integrity-' + [Guid]::NewGuid().ToString('N'))))
if (-not $fixture.StartsWith($artifactsRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe fixture path.' }
$checks = 0
function Expect-Rejected([string]$Name, [scriptblock]$Work) {
    $rejected = $false
    try { & $Work | Out-Null } catch { $rejected = $true }
    if (-not $rejected) { throw "FAIL: $Name was accepted" }
    $script:checks++
    Write-Host "PASS: $Name"
}
try {
    foreach ($program in @(
        @{ Directory='app'; Name='ScreenBridge.App' },
        @{ Directory='app/host'; Name='ScreenBridge.Host' },
        @{ Directory='app/display-agent'; Name='ScreenBridge.DisplayAgent' },
        @{ Directory='app/monitor-agent'; Name='ScreenBridge.MonitorAgent' },
        @{ Directory='app/audio-agent'; Name='ScreenBridge.AudioAgent' }
    )) {
        $dir = Join-Path $fixture $program.Directory
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        [IO.File]::WriteAllBytes((Join-Path $dir ($program.Name + '.exe')), [byte[]]@(1,2,3))
        [IO.File]::WriteAllText((Join-Path $dir ($program.Name + '.runtimeconfig.json')),
            '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}')
    }
    # The one private .NET they share.
    foreach ($runtimeFile in @('app/dotnet/host/fxr/10.0.10/hostfxr.dll', 'app/dotnet/shared/Microsoft.NETCore.App/10.0.10/coreclr.dll')) {
        $path = Join-Path $fixture $runtimeFile
        New-Item -ItemType Directory -Path (Split-Path $path -Parent) -Force | Out-Null
        [IO.File]::WriteAllBytes($path, [byte[]]@(1,2,3))
    }
    $manifest = New-ScreenBridgePackageManifest $fixture '0.8.1' ('A' * 64) 48
    $manifestPath = Join-Path $fixture 'package-manifest.json'
    Test-ScreenBridgePackageManifest $fixture $manifestPath | Out-Null
    $checks++
    Write-Host 'PASS: complete fixture accepted (hash/format only; not a runtime test)'
    # The normal installer build removes its package directory. Verification
    # must therefore work from the hash-bound manifest kept beside setup.
    $fixtureInstaller = Join-Path $fixture 'fixture-setup.exe'
    [IO.File]::WriteAllBytes($fixtureInstaller, [byte[]]@(7,8,9))
    Copy-Item -LiteralPath $manifestPath -Destination ($fixtureInstaller + '.manifest.json')
    $fixtureReceipt = [ordered]@{
        ContractGate='Pass'; BuildId=$manifest.BuildId;
        PackageManifestSha256=(Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash;
        Sha256=(Get-FileHash -LiteralPath $fixtureInstaller -Algorithm SHA256).Hash
    }
    $fixtureReceipt | ConvertTo-Json | Set-Content -LiteralPath ($fixtureInstaller + '.json') -Encoding utf8
    & (Join-Path $PSScriptRoot 'install-local.ps1') -Installer $fixtureInstaller -Installed $fixture -VerifyOnly | Out-Null
    $checks++
    Write-Host 'PASS: installed-byte verification works after package cleanup (synthetic fixture; no installer launched)'
    $fixtureReceipt.Sha256 = '0' * 64
    $fixtureReceipt | ConvertTo-Json | Set-Content -LiteralPath ($fixtureInstaller + '.json') -Encoding utf8
    Expect-Rejected 'installer receipt with different setup bytes' {
        & (Join-Path $PSScriptRoot 'install-local.ps1') -Installer $fixtureInstaller -Installed $fixture -VerifyOnly
    }
    $hostRuntime = Join-Path $fixture 'app/dotnet/shared/Microsoft.NETCore.App/10.0.10/coreclr.dll'
    $timestamp = (Get-Item -LiteralPath $hostRuntime).LastWriteTimeUtc
    [IO.File]::WriteAllBytes($hostRuntime, [byte[]]@(4,5,6))
    (Get-Item -LiteralPath $hostRuntime).LastWriteTimeUtc = $timestamp
    Expect-Rejected 'changed bytes with identical size and timestamp' { Test-ScreenBridgePackageManifest $fixture $manifestPath }
    [IO.File]::WriteAllBytes($hostRuntime, [byte[]]@(1,2,3))
    $missing = Join-Path $fixture 'app/dotnet/host/fxr/10.0.10/hostfxr.dll'
    Remove-Item -LiteralPath $missing
    Expect-Rejected 'missing private runtime' { Test-ScreenBridgePackageManifest $fixture $manifestPath }
    [IO.File]::WriteAllBytes($missing, [byte[]]@(1,2,3))
    $extra = Join-Path $fixture 'app/old.dll'
    [IO.File]::WriteAllBytes($extra, [byte[]]@(1))
    Expect-Rejected 'unlisted package dependency' { Test-ScreenBridgePackageManifest $fixture $manifestPath }
    Expect-Rejected 'unlisted installed dependency' { Test-ScreenBridgePackageManifest $fixture $manifestPath -Installed }
    Remove-Item -LiteralPath $extra
    $config = Join-Path $fixture 'app/host/ScreenBridge.Host.runtimeconfig.json'
    [IO.File]::WriteAllText($config, '{"runtimeOptions":{"framework":{"name":"Microsoft.WindowsDesktop.App","version":"10.0.0"}}}')
    Expect-Rejected 'Host needing a framework the private .NET lacks' { Assert-ScreenBridgeRuntimes $fixture }
    [IO.File]::WriteAllText($config, '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.11"}}}')
    Expect-Rejected 'Host needing a newer .NET than the private one' { Assert-ScreenBridgeRuntimes $fixture }
    [IO.File]::WriteAllText($config, '{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}')
    $ownRuntime = Join-Path $fixture 'app/host/hostfxr.dll'
    [IO.File]::WriteAllBytes($ownRuntime, [byte[]]@(1))
    Expect-Rejected 'Host carrying a runtime of its own' { Assert-ScreenBridgeRuntimes $fixture }
    Remove-Item -LiteralPath $ownRuntime
    $manifest.Files[0].Path = '../outside.exe'
    $manifest.BuildId = Get-ScreenBridgeBuildId $manifest.Version $manifest.SourceFingerprint $manifest.Files
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    Expect-Rejected 'manifest path traversal' { Test-ScreenBridgePackageManifest $fixture $manifestPath }

    $cleanupRepo = Join-Path $fixture 'cleanup-repo'
    $probeRoot = Join-Path $cleanupRepo 'windows/src/Probe'
    $probeBin = Join-Path $probeRoot 'bin'
    $apoOutput = Join-Path $cleanupRepo 'windows/native/ScreenBridge.MicApo/x64'
    $apoBin = Join-Path $cleanupRepo 'windows/native/ScreenBridge.MicApo/bin'
    $apoObj = Join-Path $cleanupRepo 'windows/native/ScreenBridge.MicApo/obj'
    $vendorBin = Join-Path $cleanupRepo 'windows/native/ScreenBridge.Capture/third_party/onevpl/bin'
    New-Item -ItemType Directory -Path $probeBin,$apoOutput,$apoBin,$apoObj,$vendorBin -Force | Out-Null
    $vendorDll = Join-Path $vendorBin 'libvpl.dll'
    [IO.File]::WriteAllBytes($vendorDll, [byte[]]@(1,2,3))
    $source = Join-Path $probeRoot 'Program.cs'
    $temporaryProject = Join-Path $probeRoot 'Probe_test_wpftmp.csproj'
    [IO.File]::WriteAllText($source, 'source fixture')
    [IO.File]::WriteAllText($temporaryProject, 'generated fixture')
    Remove-ScreenBridgeBuildIntermediates -ProjectRoot $cleanupRepo
    if (-not (Test-Path -LiteralPath $source) -or -not (Test-Path -LiteralPath $vendorDll) -or
        (Test-Path -LiteralPath $probeBin) -or
        (Test-Path -LiteralPath $temporaryProject) -or
        (Test-Path -LiteralPath $apoOutput) -or
        (Test-Path -LiteralPath $apoBin) -or
        (Test-Path -LiteralPath $apoObj)) {
        throw 'Build cleanup removed source or retained generated output.'
    }
    $checks++
    Write-Host 'PASS: build cleanup preserves source/vendor assets and removes temporary projects and APO output'
    Expect-Rejected 'cleanup of the project root' {
        Remove-ScreenBridgeBuildIntermediates -ProjectRoot $cleanupRepo -AdditionalPaths @($cleanupRepo)
    }
    Expect-Rejected 'cleanup outside the project' {
        Remove-ScreenBridgeBuildIntermediates -ProjectRoot $cleanupRepo -AdditionalPaths @((Join-Path $fixture 'app'))
    }
    Expect-Rejected 'cleanup traversal outside the project' {
        Remove-ScreenBridgeBuildIntermediates -ProjectRoot $cleanupRepo -AdditionalPaths @((Join-Path $cleanupRepo '../app'))
    }
    New-Item -ItemType Directory -Path $probeBin -Force | Out-Null
    $junction = Join-Path $probeBin 'redirect'
    New-Item -ItemType Junction -Path $junction -Target (Join-Path $fixture 'app') | Out-Null
    try {
        Expect-Rejected 'cleanup through a descendant junction' {
            Remove-ScreenBridgeBuildIntermediates -ProjectRoot $cleanupRepo
        }
        if (-not (Test-Path -LiteralPath $hostRuntime) -or -not (Test-Path -LiteralPath $source)) {
            throw 'Rejected cleanup changed a preserved file.'
        }
    }
    finally {
        # Remove the junction itself, never recurse into the target.
        [IO.Directory]::Delete($junction)
    }
    Write-Output "$checks delivery-integrity assertions passed."
}
finally {
    # Only the exact fixture created above is removed. Production artifacts stay intact.
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
