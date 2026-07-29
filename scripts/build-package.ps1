[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"

$projectRoot = Split-Path $PSScriptRoot -Parent
$androidBuildFile = Join-Path $projectRoot "android\app\build.gradle.kts"
$pairingServiceFile = Join-Path $projectRoot `
    "windows\src\ScreenBridge.App\AndroidPairingService.cs"
$androidBuildText = Get-Content -LiteralPath $androidBuildFile -Raw
$pairingServiceText = Get-Content -LiteralPath $pairingServiceFile -Raw
$androidVersionCodeMatch = [regex]::Match(
    $androidBuildText,
    '(?m)^\s*versionCode\s*=\s*(\d+)\s*$')
$packagedVersionCodeMatch = [regex]::Match(
    $pairingServiceText,
    '(?m)^\s*internal const int PackagedVersionCode\s*=\s*(\d+);')
if (-not $androidVersionCodeMatch.Success `
    -or -not $packagedVersionCodeMatch.Success) {
    throw "Unable to read the Android package version code."
}
if ($androidVersionCodeMatch.Groups[1].Value `
    -ne $packagedVersionCodeMatch.Groups[1].Value) {
    throw "The Android APK and Windows update version codes do not match."
}
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $projectRoot "artifacts\ScreenBridge"
}
$outputPath = [System.IO.Path]::GetFullPath($OutputDirectory)
$artifactsRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $projectRoot "artifacts"))
if (-not $outputPath.StartsWith(
        $artifactsRoot + [System.IO.Path]::DirectorySeparatorChar,
        [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "OutputDirectory must be inside $artifactsRoot"
}

if (Test-Path -LiteralPath $outputPath) {
    Remove-Item -LiteralPath $outputPath -Recurse -Force
}
New-Item -ItemType Directory -Path $outputPath | Out-Null

$vswhere = Join-Path ${env:ProgramFiles(x86)} `
    "Microsoft Visual Studio\Installer\vswhere.exe"
$nativeMsbuild = & $vswhere `
    -latest `
    -products * `
    -requires Microsoft.Component.MSBuild `
    -find "MSBuild\**\Bin\amd64\MSBuild.exe" |
    Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($nativeMsbuild)) {
    throw "Visual Studio C++ MSBuild was not found."
}
& $nativeMsbuild `
    (Join-Path $projectRoot `
        "windows\native\ScreenBridge.Native\ScreenBridge.Native.vcxproj") `
    "/p:Configuration=$Configuration" `
    "/p:Platform=x64" `
    "/m:1" `
    "/nr:false"
if ($LASTEXITCODE -ne 0) {
    throw "Native display-control build failed."
}

& $nativeMsbuild `
    (Join-Path $projectRoot `
        "windows\native\ScreenBridge.Capture\ScreenBridge.Capture.vcxproj") `
    "/p:Configuration=$Configuration" `
    "/p:Platform=x64" `
    "/m:1" `
    "/nr:false"
if ($LASTEXITCODE -ne 0) {
    throw "Native capture build failed."
}

& $nativeMsbuild `
    (Join-Path $projectRoot "windows\driver\ScreenBridgeIdd.sln") `
    "/p:Configuration=$Configuration" `
    "/p:Platform=x64" `
    "/p:Inf2CatUseLocalTime=true" `
    "/m:1" `
    "/nr:false"
if ($LASTEXITCODE -ne 0) {
    throw "Display driver build failed."
}

& dotnet msbuild (Join-Path $projectRoot "windows\ScreenBridge.sln") `
    -restore `
    "-p:Configuration=$Configuration" `
    -p:NuGetAudit=false `
    -m:1 `
    -nr:false `
    -p:BuildInParallel=false
if ($LASTEXITCODE -ne 0) {
    throw "Windows build failed."
}

& (Join-Path $PSScriptRoot "build-android.ps1") -Release
if ($LASTEXITCODE -ne 0) {
    throw "Android build failed."
}

$applicationOutput = Join-Path $outputPath "app"
New-Item -ItemType Directory -Path $applicationOutput | Out-Null
$displayAgentOutput = Join-Path $applicationOutput "display-agent"
$hostApplicationOutput = Join-Path $applicationOutput "host"
New-Item -ItemType Directory `
    -Path $displayAgentOutput, $hostApplicationOutput `
    -Force | Out-Null
$appOutput = Join-Path $projectRoot `
    "windows\src\ScreenBridge.App\bin\$Configuration\net10.0-windows"
$agentOutput = Join-Path $projectRoot `
    "windows\src\ScreenBridge.DisplayAgent\bin\$Configuration\net10.0-windows"
$hostOutput = Join-Path $projectRoot `
    "windows\src\ScreenBridge.Host\bin\$Configuration\net10.0"
$runtimeGroups = @(
    @{
        Source = $appOutput
        Destination = $applicationOutput
        Files = @(
            "ScreenBridge.App.exe",
            "ScreenBridge.App.dll",
            "ScreenBridge.App.deps.json",
            "ScreenBridge.App.runtimeconfig.json",
            "ScreenBridge.Native.dll",
            "ScreenBridge.Protocol.dll",
            "ScreenBridge.Windows.dll",
            "QRCoder.dll"
        )
    },
    @{
        Source = $agentOutput
        Destination = $displayAgentOutput
        Files = @(
            "ScreenBridge.DisplayAgent.exe",
            "ScreenBridge.DisplayAgent.dll",
            "ScreenBridge.DisplayAgent.deps.json",
            "ScreenBridge.DisplayAgent.runtimeconfig.json",
            "ScreenBridge.Native.dll",
            "ScreenBridge.Windows.dll"
        )
    },
    @{
        Source = $hostOutput
        Destination = $hostApplicationOutput
        Files = @(
            "ScreenBridge.Host.exe",
            "ScreenBridge.Host.dll",
            "ScreenBridge.Host.deps.json",
            "ScreenBridge.Host.runtimeconfig.json",
            "ScreenBridge.Native.dll",
            "ScreenBridge.Protocol.dll",
            "ScreenBridge.Windows.dll"
        )
    }
)
foreach ($runtimeGroup in $runtimeGroups) {
    foreach ($runtimeFileName in $runtimeGroup.Files) {
        $runtimeFile = Join-Path $runtimeGroup.Source $runtimeFileName
        if (-not (Test-Path -LiteralPath $runtimeFile)) {
            throw "Missing runtime file: $runtimeFile"
        }
        Copy-Item -LiteralPath $runtimeFile `
            -Destination $runtimeGroup.Destination `
            -Force
    }
}
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\native\ScreenBridge.Capture\x64\$Configuration\ScreenBridge.Capture.exe") `
    -Destination $hostApplicationOutput `
    -Force
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\native\ScreenBridge.Capture\x64\$Configuration\libvpl.dll") `
    -Destination $hostApplicationOutput `
    -Force

$oneVplLicenseSource = Join-Path $projectRoot `
    "windows\native\ScreenBridge.Capture\third_party\onevpl"
$oneVplLicenseDestination = Join-Path $outputPath `
    "licenses\onevpl"
New-Item -ItemType Directory `
    -Path $oneVplLicenseDestination `
    -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $oneVplLicenseSource "LICENSE.txt") `
    -Destination $oneVplLicenseDestination `
    -Force
Copy-Item -LiteralPath (
    Join-Path $oneVplLicenseSource "THIRD-PARTY-PROGRAMS.txt") `
    -Destination $oneVplLicenseDestination `
    -Force

$qrCoderLicenseDestination = Join-Path $outputPath `
    "licenses\qrcoder"
New-Item -ItemType Directory `
    -Path $qrCoderLicenseDestination `
    -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\src\ScreenBridge.App\third_party\qrcoder\LICENSE.txt") `
    -Destination $qrCoderLicenseDestination `
    -Force

$adbSource = Join-Path $projectRoot ".tools\android-sdk\platform-tools"
$adbDestination = Join-Path $applicationOutput "tools\adb"
New-Item -ItemType Directory -Path $adbDestination -Force | Out-Null
$adbRuntimeFiles = @(
    "adb.exe",
    "AdbWinApi.dll",
    "AdbWinUsbApi.dll",
    "libwinpthread-1.dll",
    "NOTICE.txt"
)
foreach ($adbRuntimeFile in $adbRuntimeFiles) {
    Copy-Item -LiteralPath (Join-Path $adbSource $adbRuntimeFile) `
        -Destination $adbDestination `
        -Force
}

$driverBuild = Join-Path $projectRoot "windows\driver\x64\Release"
$driverPackage = Join-Path $outputPath "driver"
New-Item -ItemType Directory -Path $driverPackage -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $driverBuild "ScreenBridgeIdd.cer") `
    -Destination $driverPackage
Copy-Item -Path (Join-Path $driverBuild "ScreenBridgeIdd\*") `
    -Destination $driverPackage `
    -Force
$inputDriverBuild = Join-Path `
    $projectRoot `
    "windows\driver\ScreenBridgeInput\x64\$Configuration\ScreenBridgeInput"
$inputDriverPackage = Join-Path $driverPackage "input"
New-Item -ItemType Directory `
    -Path $inputDriverPackage `
    -Force | Out-Null
Copy-Item -Path (Join-Path $inputDriverBuild "*") `
    -Destination $inputDriverPackage `
    -Force
Copy-Item -LiteralPath (Join-Path $projectRoot "windows\driver\LICENSE") `
    -Destination (Join-Path $driverPackage "LICENSE-MS-PL.txt")

$scriptsDestination = Join-Path $outputPath "scripts"
New-Item -ItemType Directory -Path $scriptsDestination -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot "scripts\install-driver.ps1") `
    -Destination $scriptsDestination
Copy-Item -LiteralPath (Join-Path $projectRoot "scripts\uninstall-driver.ps1") `
    -Destination $scriptsDestination

$androidDestination = Join-Path $outputPath "android"
New-Item -ItemType Directory -Path $androidDestination -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot "android\app\build\outputs\apk\release\app-release.apk") `
    -Destination (Join-Path $androidDestination "ScreenBridge-Android.apk")

Copy-Item -LiteralPath (Join-Path $projectRoot "THIRD_PARTY_NOTICES.md") `
    -Destination (Join-Path $outputPath "THIRD_PARTY_NOTICES.md")

Write-Host "ScreenBridge package created at $outputPath"
