[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDirectory = "",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"

$projectRoot = Split-Path $PSScriptRoot -Parent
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

if (-not $SkipBuild) {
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
        -m:1 `
        -nr:false `
        -p:BuildInParallel=false
    if ($LASTEXITCODE -ne 0) {
        throw "Windows build failed."
    }

    & (Join-Path $PSScriptRoot "build-android.ps1")
    if ($LASTEXITCODE -ne 0) {
        throw "Android build failed."
    }
}

$applicationOutput = Join-Path $outputPath "app"
New-Item -ItemType Directory -Path $applicationOutput | Out-Null
$appOutput = Join-Path $projectRoot `
    "windows\src\ScreenBridge.App\bin\$Configuration\net10.0-windows"
$agentOutput = Join-Path $projectRoot `
    "windows\src\ScreenBridge.DisplayAgent\bin\$Configuration\net10.0-windows"
$hostOutput = Join-Path $projectRoot `
    "windows\src\ScreenBridge.Host\bin\$Configuration\net10.0"
$runtimeFiles = @(
    (Join-Path $appOutput "ScreenBridge.App.exe"),
    (Join-Path $appOutput "ScreenBridge.App.dll"),
    (Join-Path $appOutput "ScreenBridge.App.deps.json"),
    (Join-Path $appOutput "ScreenBridge.App.runtimeconfig.json"),
    (Join-Path $agentOutput "ScreenBridge.DisplayAgent.exe"),
    (Join-Path $agentOutput "ScreenBridge.DisplayAgent.dll"),
    (Join-Path $agentOutput "ScreenBridge.DisplayAgent.deps.json"),
    (Join-Path $agentOutput "ScreenBridge.DisplayAgent.runtimeconfig.json"),
    (Join-Path $agentOutput "ScreenBridge.Native.dll"),
    (Join-Path $agentOutput "ScreenBridge.Windows.dll"),
    (Join-Path $hostOutput "ScreenBridge.Host.exe"),
    (Join-Path $hostOutput "ScreenBridge.Host.dll"),
    (Join-Path $hostOutput "ScreenBridge.Host.deps.json"),
    (Join-Path $hostOutput "ScreenBridge.Host.runtimeconfig.json"),
    (Join-Path $hostOutput "ScreenBridge.Protocol.dll")
)
foreach ($runtimeFile in $runtimeFiles) {
    if (-not (Test-Path -LiteralPath $runtimeFile)) {
        throw "Missing runtime file: $runtimeFile"
    }
    Copy-Item -LiteralPath $runtimeFile `
        -Destination $applicationOutput `
        -Force
}
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\native\ScreenBridge.Capture\x64\$Configuration\ScreenBridge.Capture.exe") `
    -Destination $applicationOutput `
    -Force
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\native\ScreenBridge.Capture\x64\$Configuration\libvpl.dll") `
    -Destination $applicationOutput `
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
    Join-Path $projectRoot "android\app\build\outputs\apk\debug\app-debug.apk") `
    -Destination (Join-Path $androidDestination "ScreenBridge-Android.apk")

Copy-Item -LiteralPath (Join-Path $projectRoot "docs\QUICKSTART.txt") `
    -Destination (Join-Path $outputPath "QUICKSTART.txt")
Copy-Item -LiteralPath (Join-Path $projectRoot "THIRD_PARTY_NOTICES.md") `
    -Destination (Join-Path $outputPath "THIRD_PARTY_NOTICES.md")

Write-Host "ScreenBridge package created at $outputPath"
