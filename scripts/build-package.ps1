[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version = '0.8.1',
    [string]$Configuration = "Release",
    [string]$OutputDirectory = "",
    [switch]$IncludeDevelopmentAudioDriver
)

$ErrorActionPreference = "Stop"

$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'delivery-integrity.ps1')
$sourceFingerprint = Get-ScreenBridgeSourceFingerprint $projectRoot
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

$cargoCandidates = @(
    (Get-Command cargo.exe -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty Source -First 1),
    (Join-Path $env:USERPROFILE '.cargo\bin\cargo.exe')
) | Where-Object {
    -not [string]::IsNullOrWhiteSpace($_) -and
    (Test-Path -LiteralPath $_)
}
$cargo = $cargoCandidates | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($cargo)) {
    throw 'Rust Cargo was not found. Install the Rust toolchain before packaging.'
}
$spotifyManifest = Join-Path $projectRoot `
    'rust\screenbridge-spotify\Cargo.toml'
& $cargo build --release --locked --manifest-path $spotifyManifest
if ($LASTEXITCODE -ne 0) {
    throw 'Spotify client-protocol helper build failed.'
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

if ($IncludeDevelopmentAudioDriver) {
    & $nativeMsbuild `
        (Join-Path $projectRoot `
            "windows\driver\ScreenBridgeAudio\ScreenBridgeAudio.vcxproj") `
        "/p:Configuration=$Configuration" `
        "/p:Platform=x64" `
        "/p:Inf2CatUseLocalTime=true" `
        "/m:1" `
        "/nr:false"
    if ($LASTEXITCODE -ne 0) {
        throw "Development audio driver build failed."
    }
}

& (Join-Path $PSScriptRoot "check-deck-icons.ps1")
if ($LASTEXITCODE -ne 0) {
    throw "Deck icon check failed."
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
$runtimeGroups = @(
    @{
        Project = "windows\src\ScreenBridge.App\ScreenBridge.App.csproj"
        Destination = $applicationOutput
    },
    @{
        Project = "windows\src\ScreenBridge.DisplayAgent\ScreenBridge.DisplayAgent.csproj"
        Destination = $displayAgentOutput
    },
    @{
        Project = "windows\src\ScreenBridge.Host\ScreenBridge.Host.csproj"
        Destination = $hostApplicationOutput
    },
    @{
        Project = "windows\src\ScreenBridge.MonitorAgent\ScreenBridge.MonitorAgent.csproj"
        Destination = Join-Path $applicationOutput "monitor-agent"
    }
)
foreach ($runtimeGroup in $runtimeGroups) {
    & dotnet publish (Join-Path $projectRoot $runtimeGroup.Project) `
        -c $Configuration `
        -r win-x64 `
        --self-contained true `
        "-p:Version=$Version" `
        -o $runtimeGroup.Destination `
        -p:PublishSingleFile=false `
        -p:PublishReadyToRun=false `
        -p:SatelliteResourceLanguages=zh-Hant `
        -p:DebugSymbols=false `
        -p:DebugType=None `
        -p:NuGetAudit=false `
        -m:1 `
        -nr:false `
        -p:BuildInParallel=false
    if ($LASTEXITCODE -ne 0) {
        throw "Windows publish failed: $($runtimeGroup.Project)"
    }
    $programName = [System.IO.Path]::GetFileNameWithoutExtension(
        $runtimeGroup.Project)
    $runtimeConfigPath = Join-Path $runtimeGroup.Destination (
        "$programName.runtimeconfig.json")
    $runtimeConfigText = Get-Content `
        -LiteralPath $runtimeConfigPath `
        -Raw
    if (-not $runtimeConfigText.Contains('"includedFrameworks"') `
        -or -not (Test-Path -LiteralPath (
            Join-Path $runtimeGroup.Destination 'coreclr.dll'))) {
        throw "$programName was not published as self-contained."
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

# The librespot helper reads the playlists the Spotify Web API refuses to
# list. It is built above as part of this package, then copied beside the host.
$spotifyHelper = Join-Path $projectRoot `
    "rust/screenbridge-spotify/target/release/screenbridge-spotify.exe"
if (-not (Test-Path -LiteralPath $spotifyHelper)) {
    throw 'The Spotify client-protocol helper build produced no executable.'
}
Copy-Item -LiteralPath $spotifyHelper `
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

$monitorLicenseDestination = Join-Path $outputPath "licenses\monitoring"
New-Item -ItemType Directory -Path $monitorLicenseDestination -Force | Out-Null
Get-ChildItem -LiteralPath (
    Join-Path $projectRoot "windows\src\ScreenBridge.Monitoring\third_party") `
    -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName `
            -Destination $monitorLicenseDestination -Force
    }

$webViewLicenseDestination = Join-Path $outputPath "licenses\webview2"
New-Item -ItemType Directory -Path $webViewLicenseDestination -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\src\ScreenBridge.App\third_party\webview2\LICENSE.txt") `
    -Destination $webViewLicenseDestination `
    -Force

# VB-CABLE ships as VB-Audio's own signed driver package: it is unzipped as
# published, never repackaged, so the user installs the same thing they would
# get from vb-audio.com.
$vbCableArchive = Join-Path $projectRoot `
    "third_party\vb-cable\VBCABLE_Driver_Pack45.zip"
if (-not (Test-Path -LiteralPath $vbCableArchive)) {
    throw "VB-CABLE package is missing: $vbCableArchive"
}
$vbCableDestination = Join-Path $outputPath "vb-cable"
New-Item -ItemType Directory -Path $vbCableDestination -Force | Out-Null
Expand-Archive -LiteralPath $vbCableArchive `
    -DestinationPath $vbCableDestination `
    -Force
$vbCableSetup = Join-Path $vbCableDestination "VBCABLE_Setup_x64.exe"
if (-not (Test-Path -LiteralPath $vbCableSetup)) {
    throw "VB-CABLE setup is missing from the package: $vbCableSetup"
}
$vbCableLicenseDestination = Join-Path $outputPath "licenses\vb-cable"
New-Item -ItemType Directory -Path $vbCableLicenseDestination -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $vbCableDestination "readme.txt") `
    -Destination (Join-Path $vbCableLicenseDestination "LICENSE.txt") `
    -Force

$naudioLicenseDestination = Join-Path $outputPath "licenses\naudio"
$xiaomiLicenseDestination = Join-Path $outputPath "licenses\xiaomi-tokens"
New-Item -ItemType Directory -Path $xiaomiLicenseDestination -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot `
    "windows\src\ScreenBridge.Host\third_party\xiaomi-tokens\LICENSE.txt") `
    -Destination $xiaomiLicenseDestination -Force
Copy-Item -LiteralPath (Join-Path $projectRoot `
    "windows\src\ScreenBridge.Host\third_party\xiaomi-tokens\NOTICE.txt") `
    -Destination $xiaomiLicenseDestination -Force
New-Item -ItemType Directory -Path $naudioLicenseDestination -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\src\ScreenBridge.Host\third_party\naudio\LICENSE.txt") `
    -Destination $naudioLicenseDestination `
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

$driverBuild = Join-Path $projectRoot "windows\driver\x64\$Configuration"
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
if ($IncludeDevelopmentAudioDriver) {
    $audioDriverBuild = Join-Path `
        $projectRoot `
        "windows\driver\ScreenBridgeAudio\x64\$Configuration\ScreenBridgeAudio"
    $audioDriverPackage = Join-Path $driverPackage "audio"
    New-Item -ItemType Directory `
        -Path $audioDriverPackage `
        -Force | Out-Null
    Copy-Item -Path (Join-Path $audioDriverBuild "*") `
        -Destination $audioDriverPackage `
        -Force
    Copy-Item -LiteralPath (Join-Path `
            $projectRoot `
            "windows\driver\ScreenBridgeAudio\x64\$Configuration\ScreenBridgeAudio.cer") `
        -Destination $audioDriverPackage `
        -Force
}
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

$dotnetRoot = Split-Path (Get-Command dotnet).Source -Parent
$dotnetLicenseDestination = Join-Path $outputPath 'licenses/dotnet'
New-Item -ItemType Directory -Path $dotnetLicenseDestination -Force | Out-Null
foreach ($name in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
    Copy-Item -LiteralPath (Join-Path $dotnetRoot $name) -Destination $dotnetLicenseDestination -Force
}
Get-ChildItem -LiteralPath $outputPath -Recurse -File -Filter '*.pdb' | Remove-Item -Force
if ((Get-ScreenBridgeSourceFingerprint $projectRoot) -ne $sourceFingerprint) {
    throw 'Source changed during packaging. Build again from a stable source tree.'
}
$manifest = New-ScreenBridgePackageManifest $outputPath $Version $sourceFingerprint ([int]$androidVersionCodeMatch.Groups[1].Value)
Write-Host "Build ID: $($manifest.BuildId)"
Write-Host "ScreenBridge package created at $outputPath"
