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
if ($Release -and -not (Test-Path -LiteralPath (
        Join-Path $projectRoot 'android\signing.properties'))) {
    throw 'Android release signing configuration is missing: ' +
        'android\signing.properties'
}

$javac = Get-Command javac -ErrorAction Stop
$env:JAVA_HOME = Split-Path (Split-Path $javac.Source -Parent) -Parent
$env:ANDROID_HOME = $androidSdkRoot
$env:ANDROID_SDK_ROOT = $androidSdkRoot
$env:ANDROID_USER_HOME = $androidUserHome
$env:GRADLE_USER_HOME = $gradleUserHome

$task = if ($Release) { 'assembleRelease' } else { 'assembleDebug' }
# Gradle writes warnings to stderr, and the Android SDK tools emit one about
# XML versions on every run. Under 'Stop' that turns a successful build into
# a terminating error, so the exit code is the only thing trusted here.
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    & $gradle --no-daemon --stacktrace -p (Join-Path $projectRoot 'android') $task
}
finally {
    $ErrorActionPreference = $previousPreference
}
if ($LASTEXITCODE -ne 0) {
    throw "Android Gradle build failed with exit code $LASTEXITCODE."
}

$variant = if ($Release) { 'release' } else { 'debug' }
$apk = Join-Path $projectRoot "android\app\build\outputs\apk\$variant\app-$variant.apk"
if (-not (Test-Path -LiteralPath $apk)) {
    throw "Android APK was not created: $apk"
}
Write-Host "APK: $apk"
