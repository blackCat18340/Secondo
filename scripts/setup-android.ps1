[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$toolsRoot = Join-Path $projectRoot '.tools'
$downloadsRoot = Join-Path $toolsRoot 'downloads'
$androidSdkRoot = Join-Path $toolsRoot 'android-sdk'
$commandToolsRoot = Join-Path $androidSdkRoot 'cmdline-tools\latest'
$commandToolsZip = Join-Path $downloadsRoot 'commandlinetools-win-15859902_latest.zip'

New-Item -ItemType Directory -Path $downloadsRoot -Force | Out-Null
New-Item -ItemType Directory -Path $androidSdkRoot -Force | Out-Null

$javac = Get-Command javac -ErrorAction Stop
$jdkRoot = Split-Path (Split-Path $javac.Source -Parent) -Parent
$env:JAVA_HOME = $jdkRoot

if (-not (Test-Path -LiteralPath (Join-Path $commandToolsRoot 'bin\sdkmanager.bat'))) {
    if (-not (Test-Path -LiteralPath $commandToolsZip)) {
        Invoke-WebRequest `
            -UseBasicParsing `
            -Uri 'https://dl.google.com/android/repository/commandlinetools-win-15859902_latest.zip' `
            -OutFile $commandToolsZip
    }

    $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $commandToolsZip).Hash.ToLowerInvariant()
    $expectedHash = '90ae805d20434428bffcb699c290860f19bb5f66a67e6b330067e3de801fb04a'
    if ($actualHash -ne $expectedHash) {
        throw "Android command-line tools checksum mismatch: $actualHash"
    }

    $extractRoot = Join-Path $toolsRoot 'android-commandline-extracted'
    if (-not (Test-Path -LiteralPath (Join-Path $extractRoot 'cmdline-tools\bin\sdkmanager.bat'))) {
        Expand-Archive -LiteralPath $commandToolsZip -DestinationPath $extractRoot
    }
    New-Item -ItemType Directory -Path (Split-Path $commandToolsRoot -Parent) -Force | Out-Null
    Copy-Item `
        -Path (Join-Path $extractRoot 'cmdline-tools\*') `
        -Destination $commandToolsRoot `
        -Recurse `
        -Force
}

$sdkManager = Join-Path $commandToolsRoot 'bin\sdkmanager.bat'
1..20 | ForEach-Object { 'y' } | & $sdkManager --sdk_root=$androidSdkRoot --licenses | Out-Null
& $sdkManager `
    --sdk_root=$androidSdkRoot `
    'platform-tools' `
    'platforms;android-35' `
    'build-tools;35.0.0'

# Gradle comes from the Flutter project's own wrapper, and Flutter writes
# mobile\android\local.properties from ANDROID_HOME on every build.
Write-Host "Android SDK: $androidSdkRoot"
Write-Host "JDK: $jdkRoot"
