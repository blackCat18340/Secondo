#Requires -RunAsAdministrator

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$driverRoot = Join-Path $projectRoot 'driver'
$certificate = Join-Path $driverRoot 'ScreenBridgeIdd.cer'
$deviceInstanceId = 'SWD\ScreenBridgeIdd\ScreenBridgeIdd'

Get-Process `
    -Name 'ScreenBridge.App', `
          'ScreenBridge.Host', `
          'ScreenBridge.Capture', `
          'ScreenBridge.DisplayAgent' `
    -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

& pnputil.exe /remove-device $deviceInstanceId
if ($LASTEXITCODE -notin 0, 259) {
    throw "Unable to remove the ScreenBridge display adapter."
}

$screenBridgeDrivers = Get-WindowsDriver -Online |
    Where-Object {
        $_.ProviderName -eq 'ScreenBridge' -and
        $_.OriginalFileName -like '*\ScreenBridgeIdd.inf'
    }
foreach ($driver in $screenBridgeDrivers) {
    & pnputil.exe /delete-driver $driver.Driver /uninstall /force
    if ($LASTEXITCODE -notin 0, 259) {
        throw "Unable to remove ScreenBridge driver $($driver.Driver)."
    }
}

if (Test-Path -LiteralPath $certificate) {
    $driverCertificate =
        [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
            $certificate)
    foreach ($store in 'Root', 'TrustedPublisher') {
        & certutil.exe -delstore $store $driverCertificate.Thumbprint
        if ($LASTEXITCODE -notin 0, -2146885628) {
            throw "Unable to remove the ScreenBridge certificate from $store."
        }
    }
}

Write-Host 'ScreenBridge display driver removed successfully.'
