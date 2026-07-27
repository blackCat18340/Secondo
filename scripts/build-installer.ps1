[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version = '0.3.6',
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
    $programs = @(
        @{
            Project = Join-Path $projectRoot `
                'windows\src\ScreenBridge.DisplayAgent\ScreenBridge.DisplayAgent.csproj'
            Destination = Join-Path $applicationOutput 'display-agent'
        },
        @{
            Project = Join-Path $projectRoot `
                'windows\src\ScreenBridge.Host\ScreenBridge.Host.csproj'
            Destination = Join-Path $applicationOutput 'host'
        },
        @{
            Project = Join-Path $projectRoot `
                'windows\src\ScreenBridge.App\ScreenBridge.App.csproj'
            Destination = $applicationOutput
        }
    )
    $selfContainedPublishRoot =
        Join-Path $payloadPath '.self-contained-publish'
    New-Item -ItemType Directory `
        -Path $selfContainedPublishRoot `
        -Force | Out-Null
    foreach ($program in $programs) {
        $project = $program.Project
        $programName =
            [System.IO.Path]::GetFileNameWithoutExtension($project)
        $programPublishPath =
            Join-Path $selfContainedPublishRoot $programName
        & dotnet publish $project `
            -c Release `
            -r win-x64 `
            --self-contained true `
            -o $programPublishPath `
            "-p:Version=$Version" `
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
            throw "Self-contained publish failed: $project"
        }
        $runtimeConfigPath = Join-Path $programPublishPath (
            "$programName.runtimeconfig.json")
        $runtimeConfig = Get-Content `
            -LiteralPath $runtimeConfigPath `
            -Raw |
            ConvertFrom-Json
        $includedFrameworksProperty =
            $runtimeConfig.runtimeOptions.PSObject.Properties[
                'includedFrameworks']
        if (($null -eq $includedFrameworksProperty) -or
            (@($includedFrameworksProperty.Value).Count -eq 0)) {
            throw (
                "$programName was not published as self-contained. " +
                'The installer must never require a system .NET runtime.')
        }
        New-Item -ItemType Directory `
            -Path $program.Destination `
            -Force | Out-Null
        Copy-Item `
            -Path (Join-Path $programPublishPath '*') `
            -Destination $program.Destination `
            -Recurse `
            -Force
    }
    Remove-Item `
        -LiteralPath $selfContainedPublishRoot `
        -Recurse `
        -Force

    Get-ChildItem `
        -LiteralPath $payloadPath `
        -Recurse `
        -File `
        -Filter '*.pdb' |
        Remove-Item -Force

    $requiredPayloadFiles = @(
        'app\ScreenBridge.App.exe',
        'app\host\ScreenBridge.Host.exe',
        'app\display-agent\ScreenBridge.DisplayAgent.exe',
        'app\host\ScreenBridge.Capture.exe',
        'app\host\libvpl.dll',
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
        'licenses\onevpl\LICENSE.txt',
        'licenses\onevpl\THIRD-PARTY-PROGRAMS.txt',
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

    $legacyDisplayAgentFiles = @(
        'app\ScreenBridge.DisplayAgent.exe',
        'app\ScreenBridge.DisplayAgent.dll',
        'app\ScreenBridge.DisplayAgent.deps.json',
        'app\ScreenBridge.DisplayAgent.runtimeconfig.json'
    )
    $unexpectedLegacyDisplayAgentFiles = @(
        $legacyDisplayAgentFiles | Where-Object {
            Test-Path -LiteralPath (Join-Path $payloadPath $_)
        }
    )
    if ($unexpectedLegacyDisplayAgentFiles.Count -gt 0) {
        throw 'Installer payload contains a display agent outside its ' +
            'dedicated directory: ' +
            ($unexpectedLegacyDisplayAgentFiles -join ', ')
    }

    $displayAgentPath = Join-Path `
        $payloadPath `
        'app\display-agent\ScreenBridge.DisplayAgent.exe'
    $displayAgentProcess = Start-Process `
        -FilePath $displayAgentPath `
        -ArgumentList '--package-smoke-test' `
        -WorkingDirectory (Split-Path $displayAgentPath -Parent) `
        -WindowStyle Hidden `
        -PassThru `
        -Wait
    try {
        if ($displayAgentProcess.ExitCode -ne 2) {
            throw 'Packaged display agent did not reach its managed entry ' +
                "point. Exit code: $($displayAgentProcess.ExitCode)"
        }
    }
    finally {
        $displayAgentProcess.Dispose()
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

    Write-Host "Installer: $installerPath"
}
finally {
    if (-not $KeepPayload -and
        (Test-Path -LiteralPath $payloadPath)) {
        Remove-Item -LiteralPath $payloadPath -Recurse -Force
    }
}
