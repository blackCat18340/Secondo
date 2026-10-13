#Requires -RunAsAdministrator

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$driverRoot = Join-Path $projectRoot 'driver'
$certificate = Join-Path $driverRoot 'ScreenBridgeIdd.cer'
$deviceInstanceId = 'SWD\ScreenBridgeIdd\ScreenBridgeIdd'
$inputDeviceInstanceId =
    'SWD\ScreenBridgeInput\ScreenBridgeInput'
$audioDeviceInstanceId =
    'SWD\ScreenBridgeAudio\ScreenBridgeAudio'
$audioCertificate = Join-Path `
    $driverRoot `
    'audio\ScreenBridgeAudio.cer'
$displayAgent = Join-Path `
    $projectRoot `
    'app\display-agent\ScreenBridge.DisplayAgent.exe'

Get-Process `
    -Name 'ScreenBridge.App', `
          'ScreenBridge.Host', `
          'ScreenBridge.Capture', `
          'ScreenBridge.DisplayAgent', `
          'ScreenBridge.MonitorAgent' `
    -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

if (Test-Path -LiteralPath $displayAgent) {
    try {
        $audioRemoval = Start-Process `
            -FilePath $displayAgent `
            -ArgumentList @('--remove-audio') `
            -WindowStyle Hidden `
            -Wait `
            -PassThru
    }
    catch {
        $audioRemoval = $null
    }
    if ($null -ne $audioRemoval) {
        $audioRemoval.Dispose()
    }

    try {
        $adapterRemoval = Start-Process `
            -FilePath $displayAgent `
            -ArgumentList @('--remove-adapter') `
            -WindowStyle Hidden `
            -Wait `
            -PassThru
    }
    catch {
        $adapterRemoval = $null
    }
    if ($null -ne $adapterRemoval) {
        $adapterRemoval.Dispose()
    }
    Start-Sleep -Milliseconds 750
}

& pnputil.exe /remove-device $deviceInstanceId
if ($LASTEXITCODE -notin 0, 259, 1167) {
    throw "Unable to remove the ScreenBridge display adapter."
}

& pnputil.exe /remove-device $inputDeviceInstanceId
if ($LASTEXITCODE -notin 0, 259, 1167) {
    throw "Unable to remove the ScreenBridge virtual input device."
}

& pnputil.exe /remove-device $audioDeviceInstanceId
if ($LASTEXITCODE -notin 0, 259, 1167) {
    throw "Unable to remove the ScreenBridge virtual audio device."
}

$screenBridgeDrivers = Get-WindowsDriver -Online |
    Where-Object {
        $_.ProviderName -eq 'ScreenBridge' -and
        $_.OriginalFileName -match
            '\\ScreenBridge(?:Idd|Input|Audio)\.inf$'
    }
foreach ($driver in $screenBridgeDrivers) {
    & pnputil.exe /delete-driver $driver.Driver /uninstall /force
    if ($LASTEXITCODE -notin 0, 259) {
        throw "Unable to remove ScreenBridge driver $($driver.Driver)."
    }
}

foreach ($certificatePath in @($certificate, $audioCertificate)) {
    if (-not (Test-Path -LiteralPath $certificatePath)) {
        continue
    }
    $driverCertificate =
        [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
            $certificatePath)
    foreach ($store in 'Root', 'TrustedPublisher') {
        & certutil.exe -delstore $store $driverCertificate.Thumbprint
        if ($LASTEXITCODE -notin 0, -2146885628) {
            throw "Unable to remove the ScreenBridge certificate from $store."
        }
    }
}

Write-Host 'ScreenBridge drivers removed successfully.'
