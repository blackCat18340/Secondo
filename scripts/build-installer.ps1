[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version = '0.1.0',
    [switch]$SkipBuild,
    [switch]$KeepPayload
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = Split-Path $PSScriptRoot -Parent
$artifactsRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $projectRoot 'artifacts'))
$packagePath = [System.IO.Path]::GetFullPath(
    (Join-Path $artifactsRoot 'ScreenBridge'))
$payloadPath = [System.IO.Path]::GetFullPath(
    (Join-Path $artifactsRoot 'ScreenBridge-installer-payload'))
$outputPath = [System.IO.Path]::GetFullPath(
    (Join-Path $artifactsRoot 'installer'))

foreach ($path in $packagePath, $payloadPath, $outputPath) {
    if (-not $path.StartsWith(
            $artifactsRoot +
                [System.IO.Path]::DirectorySeparatorChar,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Installer path must stay inside $artifactsRoot"
    }
}

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'build-package.ps1') `
        -Configuration Release `
        -OutputDirectory $packagePath
    if ($LASTEXITCODE -ne 0) {
        throw 'ScreenBridge package build failed.'
    }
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
if (Test-Path -LiteralPath $outputPath) {
    Remove-Item -LiteralPath $outputPath -Recurse -Force
}
New-Item -ItemType Directory -Path $payloadPath | Out-Null
New-Item -ItemType Directory -Path $outputPath | Out-Null

try {
    Copy-Item `
        -Path (Join-Path $packagePath '*') `
        -Destination $payloadPath `
        -Recurse `
        -Force

    $dotnetRoot = Split-Path (Get-Command dotnet).Source -Parent
    $dotnetLicenseFiles = @(
        (Join-Path $dotnetRoot 'LICENSE.txt'),
        (Join-Path $dotnetRoot 'ThirdPartyNotices.txt')
    )
    $dotnetLicenseDestination =
        Join-Path $payloadPath 'licenses\dotnet'
    New-Item -ItemType Directory `
        -Path $dotnetLicenseDestination `
        -Force | Out-Null
    foreach ($dotnetLicenseFile in $dotnetLicenseFiles) {
        if (-not (Test-Path -LiteralPath $dotnetLicenseFile)) {
            throw "Missing .NET license file: $dotnetLicenseFile"
        }
        Copy-Item -LiteralPath $dotnetLicenseFile `
            -Destination $dotnetLicenseDestination `
            -Force
    }

    $applicationOutput = Join-Path $payloadPath 'app'
    $projects = @(
        (Join-Path $projectRoot `
            'windows\src\ScreenBridge.DisplayAgent\ScreenBridge.DisplayAgent.csproj'),
        (Join-Path $projectRoot `
            'windows\src\ScreenBridge.Host\ScreenBridge.Host.csproj'),
        (Join-Path $projectRoot `
            'windows\src\ScreenBridge.App\ScreenBridge.App.csproj')
    )
    $publishDirectory =
        $applicationOutput +
        [System.IO.Path]::DirectorySeparatorChar
    foreach ($project in $projects) {
        & dotnet msbuild $project `
            -restore `
            -t:Publish `
            -p:Configuration=Release `
            "-p:Version=$Version" `
            -p:RuntimeIdentifier=win-x64 `
            -p:SelfContained=true `
            "-p:PublishDir=$publishDirectory" `
            -p:PublishSingleFile=false `
            -p:PublishReadyToRun=false `
            -p:SatelliteResourceLanguages=zh-Hant `
            -p:DebugSymbols=false `
            -p:DebugType=None `
            -p:BuildProjectReferences=false `
            -p:BuildInParallel=false `
            -m:1 `
            -nr:false
        if ($LASTEXITCODE -ne 0) {
            throw "Self-contained publish failed: $project"
        }
    }

    Get-ChildItem `
        -LiteralPath $payloadPath `
        -Recurse `
        -File `
        -Filter '*.pdb' |
        Remove-Item -Force

    $requiredPayloadFiles = @(
        'app\ScreenBridge.App.exe',
        'app\ScreenBridge.Host.exe',
        'app\ScreenBridge.DisplayAgent.exe',
        'app\ScreenBridge.Capture.exe',
        'app\ScreenBridge.Native.dll',
        'app\coreclr.dll',
        'app\hostfxr.dll',
        'app\tools\adb\adb.exe',
        'android\ScreenBridge-Android.apk',
        'driver\ScreenBridgeIdd.inf',
        'driver\ScreenBridgeIdd.cat',
        'driver\ScreenBridgeIdd.cer',
        'driver\LICENSE-MS-PL.txt',
        'licenses\dotnet\LICENSE.txt',
        'licenses\dotnet\ThirdPartyNotices.txt',
        'scripts\install-driver.ps1',
        'scripts\uninstall-driver.ps1',
        'THIRD_PARTY_NOTICES.md'
    )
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
    & $innoCompiler `
        "/DMyAppVersion=$Version" `
        "/DPayloadDir=$payloadPath" `
        "/DInstallerOutputDir=$outputPath" `
        $installerScript
    if ($LASTEXITCODE -ne 0) {
        throw 'Inno Setup compilation failed.'
    }

    $installerPath = Join-Path $outputPath (
        "ScreenBridge-$Version-win-x64-setup.exe")
    if (-not (Test-Path -LiteralPath $installerPath)) {
        throw "Installer was not created: $installerPath"
    }

    $installerHash =
        (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
    $hashPath = "$installerPath.sha256"
    [System.IO.File]::WriteAllText(
        $hashPath,
        "$installerHash  $([System.IO.Path]::GetFileName($installerPath))`r`n",
        [System.Text.UTF8Encoding]::new($false))

    Write-Host "Installer: $installerPath"
    Write-Host "SHA-256: $installerHash"
}
finally {
    if (-not $KeepPayload -and
        (Test-Path -LiteralPath $payloadPath)) {
        Remove-Item -LiteralPath $payloadPath -Recurse -Force
    }
}
