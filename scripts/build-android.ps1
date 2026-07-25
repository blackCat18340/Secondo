[CmdletBinding()]
param(
    [switch]$Release
)

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$toolsRoot = Join-Path $projectRoot '.tools'
$gradle = Join-Path $toolsRoot 'gradle-8.9\bin\gradle.bat'
$androidSdkRoot = Join-Path $toolsRoot 'android-sdk'
$gradleUserHome = Join-Path $toolsRoot 'gradle-home'
$androidUserHome = Join-Path $toolsRoot 'android-home'

if (-not (Test-Path -LiteralPath $gradle)) {
    & (Join-Path $PSScriptRoot 'setup-android.ps1')
}

$javac = Get-Command javac -ErrorAction Stop
$env:JAVA_HOME = Split-Path (Split-Path $javac.Source -Parent) -Parent
$env:ANDROID_HOME = $androidSdkRoot
$env:ANDROID_SDK_ROOT = $androidSdkRoot
$env:ANDROID_USER_HOME = $androidUserHome
$env:GRADLE_USER_HOME = $gradleUserHome

$task = if ($Release) { 'assembleRelease' } else { 'assembleDebug' }
& $gradle --no-daemon --stacktrace -p (Join-Path $projectRoot 'android') $task
if ($LASTEXITCODE -ne 0) {
    throw "Android Gradle build failed with exit code $LASTEXITCODE."
}

$variant = if ($Release) { 'release' } else { 'debug' }
$apk = Join-Path $projectRoot "android\app\build\outputs\apk\$variant\app-$variant.apk"
Write-Host "APK: $apk"
