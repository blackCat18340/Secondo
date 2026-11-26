[CmdletBinding()]
param(
    [switch]$Release
)

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$toolsRoot = Join-Path $projectRoot '.tools'
$flutter = Join-Path $toolsRoot 'flutter\bin\flutter.bat'
$androidSdkRoot = Join-Path $toolsRoot 'android-sdk'
$gradleUserHome = Join-Path $toolsRoot 'gradle-home'
$androidUserHome = Join-Path $toolsRoot 'android-home'

if (-not (Test-Path -LiteralPath $androidSdkRoot)) {
    & (Join-Path $PSScriptRoot 'setup-android.ps1')
}
if (-not (Test-Path -LiteralPath $flutter)) {
    throw 'Flutter SDK is missing. Install Flutter 3.47.8 in .tools\flutter or run scripts\setup-flutter.ps1.'
}
if ($Release -and -not (Test-Path -LiteralPath (
        Join-Path $projectRoot 'secrets\android\signing.properties'))) {
    throw 'Android release signing configuration is missing: ' +
        'secrets\android\signing.properties'
}

$javac = Get-Command javac -ErrorAction Stop
$env:JAVA_HOME = Split-Path (Split-Path $javac.Source -Parent) -Parent
$env:ANDROID_HOME = $androidSdkRoot
$env:ANDROID_SDK_ROOT = $androidSdkRoot
$env:ANDROID_USER_HOME = $androidUserHome
$env:GRADLE_USER_HOME = $gradleUserHome

$variant = if ($Release) { 'release' } else { 'debug' }
$env:PUB_CACHE = Join-Path $toolsRoot 'pub-cache'
# Gradle writes warnings to stderr, and the Android SDK tools emit one about
# XML versions on every run. Under 'Stop' that turns a successful build into
# a terminating error, so the exit code is the only thing trusted here.
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    Push-Location (Join-Path $projectRoot 'mobile')
    & $flutter pub get --enforce-lockfile
    if ($LASTEXITCODE -ne 0) { throw 'Flutter dependency restore failed.' }
    # Phones only: 32- and 64-bit ARM. The x86_64 build (emulators and
    # Chromebooks) was a third of the APK and no phone loads it.
    & $flutter build apk "--$variant" --no-pub --target-platform android-arm,android-arm64
}
finally {
    Pop-Location
    $ErrorActionPreference = $previousPreference
}
if ($LASTEXITCODE -ne 0) {
    throw "Flutter Android build failed with exit code $LASTEXITCODE."
}

$variant = if ($Release) { 'release' } else { 'debug' }
$apk = Join-Path $projectRoot "mobile\build\app\outputs\flutter-apk\app-$variant.apk"
if (-not (Test-Path -LiteralPath $apk)) {
    throw "Android APK was not created: $apk"
}
Write-Host "APK: $apk"
