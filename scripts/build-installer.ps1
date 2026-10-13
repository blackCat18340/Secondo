[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version = '0.8.1',
    [string]$OutputDirectory = '',
    [switch]$IncludeDevelopmentAudioDriver
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'delivery-integrity.ps1')
$artifactsRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $projectRoot 'artifacts'))
$packagePath = [System.IO.Path]::GetFullPath(
    (Join-Path $artifactsRoot 'ScreenBridge'))
$payloadPath = [System.IO.Path]::GetFullPath(
    (Join-Path $artifactsRoot 'ScreenBridge-installer-payload'))
$outputPath = if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    [System.IO.Path]::GetFullPath(
        (Join-Path $artifactsRoot 'installer'))
}
else {
    [System.IO.Path]::GetFullPath($OutputDirectory)
}

foreach ($path in $packagePath, $payloadPath, $outputPath) {
    if (-not $path.StartsWith(
            $artifactsRoot +
                [System.IO.Path]::DirectorySeparatorChar,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Installer path must stay inside $artifactsRoot"
    }
}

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

if (Test-Path -LiteralPath $payloadPath) {
    Remove-Item -LiteralPath $payloadPath -Recurse -Force
}
New-Item -ItemType Directory -Path $payloadPath | Out-Null
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null

try {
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
        "/DInstallerOutputDir=$outputPath"
    )
    if ($IncludeDevelopmentAudioDriver) {
        $innoArguments += '/DIncludeDevelopmentAudioDriver=1'
    }
    $innoArguments += $installerScript
    & $innoCompiler @innoArguments
    if ($LASTEXITCODE -ne 0) {
        throw 'Inno Setup compilation failed.'
    }

    $installerPath = Join-Path $outputPath (
        "ScreenBridge-$Version-win-x64-setup.exe")
    if (-not (Test-Path -LiteralPath $installerPath)) {
        throw "Installer was not created: $installerPath"
    }

    if ((Get-ScreenBridgeSourceFingerprint $projectRoot) -ne $verified.SourceFingerprint) {
        throw 'Source changed during installer compilation. This installer is not verified.'
    }
    $receipt = [ordered]@{ Schema=1; BuildId=$verified.BuildId; Version=$Version;
        SourceFingerprint=$verified.SourceFingerprint; Installer=(Split-Path $installerPath -Leaf);
        Sha256=(Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash;
        PackageManifestSha256=(Get-FileHash -LiteralPath (Join-Path $packagePath 'package-manifest.json') -Algorithm SHA256).Hash;
        ContractGate='Pending'; AcceptanceComplete=$false;
        BuiltAt=[DateTimeOffset]::UtcNow.ToString('o') }
    $receipt | ConvertTo-Json | Set-Content -LiteralPath ($installerPath + '.json') -Encoding utf8
    $acceptancePath = Join-Path $artifactsRoot ('acceptance/' + $verified.BuildId)
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'verify-acceptance.ps1') `
        -Package $packagePath -Installer $installerPath -OutputDirectory $acceptancePath
    if ($LASTEXITCODE -ne 0) { throw 'Installer contract acceptance failed. See artifacts/acceptance.' }
    $acceptance = Get-Content -LiteralPath (Join-Path $acceptancePath 'report.json') -Raw -Encoding utf8 | ConvertFrom-Json
    $receipt.ContractGate = 'Pass'
    $receipt.AcceptanceComplete = $acceptance.AcceptanceComplete
    $receipt | ConvertTo-Json | Set-Content -LiteralPath ($installerPath + '.json') -Encoding utf8
    Write-Host "Installer: $installerPath"
    Write-Host "Build ID: $($verified.BuildId)"
}
finally {
    if (Test-Path -LiteralPath $payloadPath) {
        Remove-Item -LiteralPath $payloadPath -Recurse -Force
    }
}
