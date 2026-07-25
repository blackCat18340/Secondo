[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$adb = Join-Path $projectRoot '.tools\android-sdk\platform-tools\adb.exe'
$apk = Join-Path $projectRoot 'android\app\build\outputs\apk\debug\app-debug.apk'

if (-not (Test-Path -LiteralPath $adb)) {
    throw 'Android platform-tools are not installed. Run setup-android.ps1 first.'
}
if (-not (Test-Path -LiteralPath $apk)) {
    throw 'Android APK is missing. Run build-android.ps1 first.'
}

& $adb devices
& $adb install -r $apk
if ($LASTEXITCODE -ne 0) {
    throw "adb install failed with exit code $LASTEXITCODE."
}
& $adb shell am start -n com.screenbridge.client/.MainActivity
