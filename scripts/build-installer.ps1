[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version = '0.8.1',
    [string]$OutputDirectory = '',
    [switch]$IncludeDevelopmentAudioDriver,
    [switch]$KeepBuildIntermediates
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = Split-Path $PSScriptRoot -Parent

# The acceptance harnesses read source files through relative paths, so they
# resolve against the current directory rather than the repository. Started
# from anywhere but the root -- windows\, say -- they look for
# windows\windows\src\... , fail to find it, and the contract gate reports a
# broken installer instead of a build run from the wrong folder. A build
# script owns its working directory; it does not inherit one.
Set-Location -LiteralPath $projectRoot
. (Join-Path $PSScriptRoot 'delivery-integrity.ps1')
. (Join-Path $PSScriptRoot 'build-cleanup.ps1')
$artifactsRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $projectRoot 'artifacts'))
$scratchRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $artifactsRoot ('.build\installer-' +
        [guid]::NewGuid().ToString('N'))))
$packagePath = Join-Path $scratchRoot 'package'
$payloadPath = Join-Path $scratchRoot 'payload'
$compilerOutputPath = Join-Path $scratchRoot 'installer'
$acceptanceScratchPath = Join-Path $scratchRoot 'acceptance'
$outputPath = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    [System.IO.Path]::GetFullPath(
        (Join-Path $artifactsRoot 'installer'))
}
else {
    [System.IO.Path]::GetFullPath($OutputDirectory)
}

foreach ($path in $scratchRoot, $packagePath, $payloadPath,
        $compilerOutputPath, $acceptanceScratchPath, $outputPath) {
    if (-not $path.StartsWith(
            $artifactsRoot +
                [System.IO.Path]::DirectorySeparatorChar,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Installer path must stay inside $artifactsRoot"
    }
}

$innoCandidates = @(
    (Get-Command ISCC.exe -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty Source -First 1),
    (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 7\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
) | Where-Object {
    -not [string]::IsNullOrWhiteSpace($_) -and
    (Test-Path -LiteralPath $_)
}
$innoCompiler = $innoCandidates | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($innoCompiler)) {
    throw 'Inno Setup compiler was not found. Install it with: ' +
        'winget install --id JRSoftware.InnoSetup -e'
}

try {
    New-Item -ItemType Directory -Path $scratchRoot -Force | Out-Null
    & (Join-Path $PSScriptRoot 'build-package.ps1') `
        -Version $Version `
        -Configuration Release `
        -OutputDirectory $packagePath `
        -IncludeDevelopmentAudioDriver:$IncludeDevelopmentAudioDriver
    if ($LASTEXITCODE -ne 0) {
        throw 'ScreenBridge package build failed.'
    }

    if (-not (Test-Path -LiteralPath (
            Join-Path $packagePath 'app\ScreenBridge.App.exe'))) {
        throw "ScreenBridge package is missing: $packagePath"
    }

    New-Item -ItemType Directory -Path $payloadPath | Out-Null
    New-Item -ItemType Directory -Path $compilerOutputPath | Out-Null
    New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
    Copy-Item `
        -Path (Join-Path $packagePath '*') `
        -Destination $payloadPath `
        -Recurse `
        -Force

    # Compile precisely the package that was verified; never publish it again.
    $verified = Test-ScreenBridgePackageManifest $payloadPath (Join-Path $packagePath 'package-manifest.json')

    $requiredPayloadFiles = @(
        'app\ScreenBridge.App.exe',
        'app\host\ScreenBridge.Host.exe',
        'app\host\ScreenBridge.Native.dll',
        'app\display-agent\ScreenBridge.DisplayAgent.exe',
        'app\host\ScreenBridge.Capture.exe',
        'app\host\libvpl.dll',
        'app\ScreenBridge.Monitoring.dll',
        'app\LibreHardwareMonitorLib.dll',
        'app\host\ScreenBridge.Monitoring.dll',
        'app\host\LibreHardwareMonitorLib.dll',
        'app\monitor-agent\ScreenBridge.MonitorAgent.exe',
        'app\monitor-agent\ScreenBridge.Monitoring.dll',
        'app\monitor-agent\LibreHardwareMonitorLib.dll',
        'app\monitor-agent\coreclr.dll',
        'app\ScreenBridge.Native.dll',
        'app\coreclr.dll',
        'app\hostfxr.dll',
        'app\tools\adb\adb.exe',
        'android\ScreenBridge-Android.apk',
        'driver\ScreenBridgeIdd.inf',
        'driver\ScreenBridgeIdd.cat',
        'driver\ScreenBridgeIdd.cer',
        'driver\LICENSE-MS-PL.txt',
        'driver\input\ScreenBridgeInput.inf',
        'driver\input\ScreenBridgeInput.cat',
        'driver\input\ScreenBridgeInput.dll',
        'licenses\dotnet\LICENSE.txt',
        'licenses\dotnet\ThirdPartyNotices.txt',
        'licenses\onevpl\LICENSE.txt',
        'licenses\onevpl\THIRD-PARTY-PROGRAMS.txt',
        'licenses\qrcoder\LICENSE.txt',
        'licenses\webview2\LICENSE.txt',
        'licenses\monitoring\LICENSE-MPL-2.0.txt',
        'licenses\monitoring\LICENSE-HidSharp.txt',
        'licenses\monitoring\NOTICE.txt',
        'vb-cable\VBCABLE_Setup_x64.exe',
        'licenses\vb-cable\LICENSE.txt',
        'scripts\install-driver.ps1',
        'scripts\uninstall-driver.ps1',
        'THIRD_PARTY_NOTICES.md'
    )
    if ($IncludeDevelopmentAudioDriver) {
        $requiredPayloadFiles += @(
            'driver\audio\ScreenBridgeAudio.inf',
            'driver\audio\ScreenBridgeAudio.cat',
            'driver\audio\ScreenBridgeAudio.sys',
            'driver\audio\ScreenBridgeAudio.cer'
        )
    }
    $missingPayloadFiles = @(
        $requiredPayloadFiles | Where-Object {
            -not (Test-Path -LiteralPath (
                Join-Path $payloadPath $_))
        }
    )
    if ($missingPayloadFiles.Count -gt 0) {
        throw 'Installer payload is incomplete: ' +
            ($missingPayloadFiles -join ', ')
    }

    $installerScript =
        Join-Path $projectRoot 'installer\ScreenBridge.iss'
    $innoArguments = @(
        "/DMyAppVersion=$Version",
        "/DPayloadDir=$payloadPath",
        "/DInstallerOutputDir=$compilerOutputPath"
    )
    if ($IncludeDevelopmentAudioDriver) {
        $innoArguments += '/DIncludeDevelopmentAudioDriver=1'
    }
    $innoArguments += $installerScript
    & $innoCompiler @innoArguments
    if ($LASTEXITCODE -ne 0) {
        throw 'Inno Setup compilation failed.'
    }

    $stagedInstallerPath = Join-Path $compilerOutputPath (
        "ScreenBridge-$Version-win-x64-setup.exe")
    if (-not (Test-Path -LiteralPath $stagedInstallerPath)) {
        throw "Installer was not created: $stagedInstallerPath"
    }

    if ((Get-ScreenBridgeSourceFingerprint $projectRoot) -ne $verified.SourceFingerprint) {
        throw 'Source changed during installer compilation. This installer is not verified.'
    }
    $receipt = [ordered]@{ Schema=1; BuildId=$verified.BuildId; Version=$Version;
        SourceFingerprint=$verified.SourceFingerprint; Installer=(Split-Path $stagedInstallerPath -Leaf);
        Sha256=(Get-FileHash -LiteralPath $stagedInstallerPath -Algorithm SHA256).Hash;
        PackageManifestSha256=(Get-FileHash -LiteralPath (Join-Path $packagePath 'package-manifest.json') -Algorithm SHA256).Hash;
        ContractGate='Pending'; AcceptanceComplete=$false; ContractChecks=@();
        BuiltAt=[DateTimeOffset]::UtcNow.ToString('o') }
    $receipt | ConvertTo-Json -Depth 8 | Set-Content `
        -LiteralPath ($stagedInstallerPath + '.json') -Encoding utf8
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'verify-acceptance.ps1') `
        -Package $packagePath -Installer $stagedInstallerPath `
        -OutputDirectory $acceptanceScratchPath
    if ($LASTEXITCODE -ne 0) {
        $failureDirectory = Join-Path $projectRoot ('trash\build-failures\' + (Split-Path $scratchRoot -Leaf))
        New-Item -ItemType Directory -Path $failureDirectory -Force | Out-Null
        foreach ($evidenceName in @('report.json', 'windows.json', 'windows.txt', 'native-media.json', 'native-media.txt')) {
            $evidencePath = Join-Path $acceptanceScratchPath $evidenceName
            if (Test-Path -LiteralPath $evidencePath) {
                Copy-Item -LiteralPath $evidencePath -Destination $failureDirectory
            }
        }
        throw "Installer contract acceptance failed. Evidence retained in $failureDirectory"
    }
    $acceptance = Get-Content `
        -LiteralPath (Join-Path $acceptanceScratchPath 'report.json') `
        -Raw -Encoding utf8 | ConvertFrom-Json
    $receipt.ContractGate = 'Pass'
    $receipt.AcceptanceComplete = $acceptance.AcceptanceComplete
    $receipt.ContractChecks = @($acceptance.Checks | Select-Object Name, Status, Scope, Evidence)
    $receipt | ConvertTo-Json -Depth 8 | Set-Content `
        -LiteralPath ($stagedInstallerPath + '.json') -Encoding utf8

    $installerPath = Join-Path $outputPath (
        Split-Path $stagedInstallerPath -Leaf)
    foreach ($finalFile in $installerPath, ($installerPath + '.json'), ($installerPath + '.manifest.json')) {
        if (Test-Path -LiteralPath $finalFile) {
            Remove-Item -LiteralPath $finalFile -Force
        }
    }
    Move-Item -LiteralPath $stagedInstallerPath -Destination $installerPath
    Move-Item -LiteralPath ($stagedInstallerPath + '.json') `
        -Destination ($installerPath + '.json')
    Copy-Item -LiteralPath (Join-Path $packagePath 'package-manifest.json') `
        -Destination ($installerPath + '.manifest.json')

    Write-Host "Installer: $installerPath"
    Write-Host "Build ID: $($verified.BuildId)"
}
finally {
    if (-not $KeepBuildIntermediates) {
        Remove-ScreenBridgeBuildIntermediates `
            -ProjectRoot $projectRoot `
            -AdditionalPaths @($scratchRoot)
        $scratchParent = Split-Path $scratchRoot -Parent
        if ((Test-Path -LiteralPath $scratchParent) -and
            -not (Get-ChildItem -LiteralPath $scratchParent -Force)) {
            Remove-Item -LiteralPath $scratchParent -Force
        }
    }
}
