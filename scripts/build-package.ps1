[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version = '1.1.0',
    [string]$Configuration = "Release",
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"

$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'delivery-integrity.ps1')
$sourceFingerprint = Get-SecondoSourceFingerprint $projectRoot
$androidBuildFile = Join-Path $projectRoot "mobile\pubspec.yaml"
$pairingServiceFile = Join-Path $projectRoot `
    "windows\src\Secondo.App\AndroidPairingService.cs"
$androidBuildText = Get-Content -LiteralPath $androidBuildFile -Raw
$pairingServiceText = Get-Content -LiteralPath $pairingServiceFile -Raw
$androidVersionCodeMatch = [regex]::Match(
    $androidBuildText,
    '(?m)^version:\s*\d+\.\d+\.\d+\+(\d+)\s*$')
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
    $OutputDirectory = Join-Path $projectRoot "artifacts\Secondo"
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
# The media panel fonts are part of the app's content; the publish below
# picks them up from .tools/fonts.
& (Join-Path $PSScriptRoot 'fetch-fonts.ps1')
$fontCatalog = Get-Content -LiteralPath (Join-Path $projectRoot 'assets\fonts\catalog.json') -Raw -Encoding utf8 | ConvertFrom-Json

$spotifyManifest = Join-Path $projectRoot `
    'windows\native\secondo-spotify\Cargo.toml'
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
        "windows\native\Secondo.Native\Secondo.Native.vcxproj") `
    "/p:Configuration=$Configuration" `
    "/p:Platform=x64" `
    "/m:1" `
    "/nr:false"
if ($LASTEXITCODE -ne 0) {
    throw "Native display-control build failed."
}

& $nativeMsbuild `
    (Join-Path $projectRoot `
        "windows\native\Secondo.Capture\Secondo.Capture.vcxproj") `
    "/p:Configuration=$Configuration" `
    "/p:Platform=x64" `
    "/m:1" `
    "/nr:false"
if ($LASTEXITCODE -ne 0) {
    throw "Native capture build failed."
}

# The drivers are test-signed with a certificate of Secondo's own. Left to
# itself the WDK makes one named after the Windows account that builds them,
# and every user who installs Secondo then trusts that name.
$driverSigningSubject = 'CN=Secondo Driver Test Signing'
$driverSigning = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $driverSigningSubject -and $_.NotAfter -gt (Get-Date).AddYears(1) } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1
if ($null -eq $driverSigning) {
    $driverSigning = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject $driverSigningSubject `
        -KeyAlgorithm RSA `
        -KeyLength 3072 `
        -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddYears(10) `
        -CertStoreLocation Cert:\CurrentUser\My
}

& $nativeMsbuild `
    (Join-Path $projectRoot "windows\driver\SecondoIdd.sln") `
    "/p:Configuration=$Configuration" `
    "/p:Platform=x64" `
    "/p:Inf2CatUseLocalTime=true" `
    "/p:SignMode=TestSign" `
    "/p:TestCertificate=$($driverSigning.Subject) | $($driverSigning.Thumbprint)" `
    "/m:1" `
    "/nr:false"
if ($LASTEXITCODE -ne 0) {
    throw "Display driver build failed."
}

& $nativeMsbuild (Join-Path $projectRoot 'windows\native\Secondo.MicApo\Secondo.MicApo.vcxproj') "/p:Configuration=$Configuration" /p:Platform=x64 /m:1 /nr:false /v:minimal
if ($LASTEXITCODE -ne 0) { throw 'Microphone soundboard APO build failed.' }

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
# The agents first: the app and the host build the monitor agent as a
# dependency, and what that leaves behind must not stand in for its own
# publish.
$runtimeGroups = @(
    @{
        Project = "windows\src\Secondo.DisplayAgent\Secondo.DisplayAgent.csproj"
        Destination = $displayAgentOutput
    },
    @{
        Project = "windows\src\Secondo.MonitorAgent\Secondo.MonitorAgent.csproj"
        Destination = Join-Path $applicationOutput "monitor-agent"
    },
    @{
        Project = "windows\src\Secondo.AudioAgent\Secondo.AudioAgent.csproj"
        Destination = Join-Path $applicationOutput "audio-agent"
    },
    @{
        Project = "windows\src\Secondo.App\Secondo.App.csproj"
        Destination = $applicationOutput
    },
    @{
        Project = "windows\src\Secondo.Host\Secondo.Host.csproj"
        Destination = $hostApplicationOutput
    }
)
# One private .NET in app\dotnet serves all five programs. Each used to carry
# its own copy, five identical runtimes that were 400 MB of the install. The
# programs still need no .NET on the machine: each one's launcher is built to
# look only in app\dotnet, relative to itself.
$dotnetRoot = Join-Path $applicationOutput 'dotnet'
foreach ($runtimeGroup in $runtimeGroups) {
    # Every program folder is app itself or directly inside it.
    $relativeDotnet = if ($runtimeGroup.Destination -eq $applicationOutput) { '.\dotnet' } else { '..\dotnet' }
    # A launcher left over from an earlier build has no runtime path in it and
    # would quietly use whatever .NET the machine has: fine here, missing on a
    # user's PC. Publish each program from a clean build of it.
    $projectDirectory = Split-Path (Join-Path $projectRoot $runtimeGroup.Project) -Parent
    foreach ($leftover in 'bin', 'obj') {
        Remove-Item -LiteralPath (Join-Path $projectDirectory $leftover) -Recurse -Force -ErrorAction SilentlyContinue
    }
    # The dotnet CLI reads a bare '..' in a property as a second project, so
    # the path goes to MSBuild escaped.
    $escapedDotnet = $relativeDotnet.Replace('.', '%2E').Replace('\', '%5C')
    & dotnet publish (Join-Path $projectRoot $runtimeGroup.Project) `
        -c $Configuration `
        -r win-x64 `
        --self-contained false `
        "-p:AppHostRelativeDotNet=$escapedDotnet" `
        "-p:Version=$Version" `
        -o $runtimeGroup.Destination `
        -p:PublishSingleFile=false `
        -p:PublishReadyToRun=false `
        -p:UseSharedCompilation=false `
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
    if ($runtimeConfigText.Contains('"includedFrameworks"') `
        -or (Test-Path -LiteralPath (
            Join-Path $runtimeGroup.Destination 'hostfxr.dll'))) {
        throw "$programName was published with a runtime of its own."
    }
    $launcherText = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes(
        (Join-Path $runtimeGroup.Destination "$programName.exe")))
    if ($launcherText.IndexOf($relativeDotnet + [char]0, [StringComparison]::Ordinal) -lt 0) {
        throw "$programName's launcher does not look in $relativeDotnet for .NET."
    }
}
# The app and the host reference the monitor agent only so it gets built. Its
# runtime files land beside them as well, where nothing runs them.
foreach ($programFolder in $applicationOutput, $hostApplicationOutput) {
    Get-ChildItem -LiteralPath $programFolder -Filter 'Secondo.MonitorAgent.*' -File | Remove-Item -Force
}
# The runtime the SDK targets, copied from this machine's .NET install: the
# resolver, the base framework and the desktop one (WPF and Windows Forms).
# ponytail: takes the newest installed 10.0.x; pin it if builds must match.
$installedDotnet = Split-Path (Get-Command dotnet -ErrorAction Stop).Source -Parent
$runtimeVersion = (Get-ChildItem -LiteralPath (Join-Path $installedDotnet 'shared\Microsoft.WindowsDesktop.App') -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+$' } |
    Sort-Object { [version]$_.Name } |
    Select-Object -Last 1).Name
if (-not $runtimeVersion) { throw 'The .NET 10 desktop runtime is not installed on this machine.' }
foreach ($part in @(
    "host\fxr\$runtimeVersion",
    "shared\Microsoft.NETCore.App\$runtimeVersion",
    "shared\Microsoft.WindowsDesktop.App\$runtimeVersion"
)) {
    $source = Join-Path $installedDotnet $part
    if (-not (Test-Path -LiteralPath $source -PathType Container)) {
        throw "The .NET $runtimeVersion runtime is incomplete: $source"
    }
    $target = Join-Path $dotnetRoot $part
    New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination $target -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $projectRoot "windows\native\Secondo.MicApo\bin\x64\$Configuration\Secondo.MicApo.dll") -Destination (Join-Path $applicationOutput 'audio-agent\Secondo.MicApo.dll')

Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\native\Secondo.Capture\x64\$Configuration\Secondo.Capture.exe") `
    -Destination $hostApplicationOutput `
    -Force
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\native\Secondo.Capture\x64\$Configuration\libvpl.dll") `
    -Destination $hostApplicationOutput `
    -Force

# The librespot helper reads the playlists the Spotify Web API refuses to
# list. It is built above as part of this package, then copied beside the host.
$spotifyHelper = Join-Path $projectRoot `
    "windows/native/secondo-spotify/target/release/secondo-spotify.exe"
if (-not (Test-Path -LiteralPath $spotifyHelper)) {
    throw 'The Spotify client-protocol helper build produced no executable.'
}
Copy-Item -LiteralPath $spotifyHelper `
    -Destination $hostApplicationOutput `
    -Force

$oneVplLicenseSource = Join-Path $projectRoot `
    "windows\native\Secondo.Capture\third_party\onevpl"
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

# AMD's AMF headers ship in source form only; the runtime itself comes with
# the display driver, so nothing but the licence travels in the package.
$amfLicenseDestination = Join-Path $outputPath "licenses\amf"
New-Item -ItemType Directory `
    -Path $amfLicenseDestination `
    -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\native\Secondo.Capture\third_party\amf\LICENSE.txt") `
    -Destination $amfLicenseDestination `
    -Force

$qrCoderLicenseDestination = Join-Path $outputPath `
    "licenses\qrcoder"
New-Item -ItemType Directory `
    -Path $qrCoderLicenseDestination `
    -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\src\Secondo.App\third_party\qrcoder\LICENSE.txt") `
    -Destination $qrCoderLicenseDestination `
    -Force

$monitorLicenseDestination = Join-Path $outputPath "licenses\monitoring"
New-Item -ItemType Directory -Path $monitorLicenseDestination -Force | Out-Null
Get-ChildItem -LiteralPath (
    Join-Path $projectRoot "windows\src\Secondo.Monitoring\third_party") `
    -File | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName `
            -Destination $monitorLicenseDestination -Force
    }

$webViewLicenseDestination = Join-Path $outputPath "licenses\webview2"
New-Item -ItemType Directory -Path $webViewLicenseDestination -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\src\Secondo.App\third_party\webview2\LICENSE.txt") `
    -Destination $webViewLicenseDestination `
    -Force


$naudioLicenseDestination = Join-Path $outputPath "licenses\naudio"
$xiaomiLicenseDestination = Join-Path $outputPath "licenses\xiaomi-tokens"
New-Item -ItemType Directory -Path $xiaomiLicenseDestination -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot `
    "windows\src\Secondo.Host\third_party\xiaomi-tokens\LICENSE.txt") `
    -Destination $xiaomiLicenseDestination -Force
Copy-Item -LiteralPath (Join-Path $projectRoot `
    "windows\src\Secondo.Host\third_party\xiaomi-tokens\NOTICE.txt") `
    -Destination $xiaomiLicenseDestination -Force
New-Item -ItemType Directory -Path $naudioLicenseDestination -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot `
        "windows\src\Secondo.Host\third_party\naudio\LICENSE.txt") `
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
Copy-Item -LiteralPath (Join-Path $driverBuild "SecondoIdd.cer") `
    -Destination $driverPackage
Copy-Item -Path (Join-Path $driverBuild "SecondoIdd\*") `
    -Destination $driverPackage `
    -Force
$inputDriverBuild = Join-Path `
    $projectRoot `
    "windows\driver\SecondoInput\x64\$Configuration\SecondoInput"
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
Copy-Item -LiteralPath (Join-Path $projectRoot 'scripts\install-mic-apo.ps1') -Destination $scriptsDestination
Copy-Item -LiteralPath (Join-Path $projectRoot "scripts\install-driver.ps1") `
    -Destination $scriptsDestination
Copy-Item -LiteralPath (Join-Path $projectRoot "scripts\uninstall-driver.ps1") `
    -Destination $scriptsDestination

$androidDestination = Join-Path $outputPath "android"
New-Item -ItemType Directory -Path $androidDestination -Force | Out-Null
Copy-Item -LiteralPath (
    Join-Path $projectRoot "mobile\build\app\outputs\flutter-apk\app-release.apk") `
    -Destination (Join-Path $androidDestination "Secondo-Android.apk")

Copy-Item -LiteralPath (Join-Path $projectRoot "THIRD_PARTY_NOTICES.md") `
    -Destination (Join-Path $outputPath "THIRD_PARTY_NOTICES.md")

$dotnetRoot = Split-Path (Get-Command dotnet).Source -Parent
$fontLicenseDestination = Join-Path $outputPath 'licenses\fonts'
New-Item -ItemType Directory -Path $fontLicenseDestination -Force | Out-Null
foreach ($font in $fontCatalog.fonts) {
    if (-not (Test-Path -LiteralPath (Join-Path $applicationOutput "fonts\$($font.id)\$($font.file)"))) {
        throw "The package is missing the font $($font.id)."
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot ".tools\fonts\$($font.id)\LICENSE.txt") `
        -Destination (Join-Path $fontLicenseDestination "$($font.id).txt")
}

if (-not (Test-Path -LiteralPath (Join-Path $applicationOutput 'presets\media\presets.json'))) {
    throw 'The package is missing the preset media panel layouts.'
}

$dotnetLicenseDestination = Join-Path $outputPath 'licenses/dotnet'
New-Item -ItemType Directory -Path $dotnetLicenseDestination -Force | Out-Null
foreach ($name in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
    Copy-Item -LiteralPath (Join-Path $dotnetRoot $name) -Destination $dotnetLicenseDestination -Force
}
Get-ChildItem -LiteralPath $outputPath -Recurse -File -Filter '*.pdb' | Remove-Item -Force
if ((Get-SecondoSourceFingerprint $projectRoot) -ne $sourceFingerprint) {
    throw 'Source changed during packaging. Build again from a stable source tree.'
}
$manifest = New-SecondoPackageManifest $outputPath $Version $sourceFingerprint ([int]$androidVersionCodeMatch.Groups[1].Value)
Write-Host "Build ID: $($manifest.BuildId)"
Write-Host "Secondo package created at $outputPath"
