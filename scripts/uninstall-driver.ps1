#Requires -RunAsAdministrator

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$driverRoot = Join-Path $projectRoot 'driver'
$certificate = Join-Path $driverRoot 'SecondoIdd.cer'
$deviceInstanceId = 'SWD\SecondoIdd\SecondoIdd'
$inputDeviceInstanceId =
    'SWD\SecondoInput\SecondoInput'
$audioDeviceInstanceId =
    'SWD\SecondoAudio\SecondoAudio'
$audioCertificate = Join-Path `
    $driverRoot `
    'audio\SecondoAudio.cer'
$displayAgent = Join-Path `
    $projectRoot `
    'app\display-agent\Secondo.DisplayAgent.exe'

Get-Process `
    -Name 'Secondo.App', `
          'Secondo.Host', `
          'Secondo.Capture', `
          'Secondo.DisplayAgent', `
          'Secondo.MonitorAgent' `
    -ErrorAction SilentlyContinue |
    Stop-Process -Force -ErrorAction SilentlyContinue

if (Test-Path -LiteralPath $displayAgent) {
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
    throw "Unable to remove the Secondo display adapter."
}

& pnputil.exe /remove-device $inputDeviceInstanceId
if ($LASTEXITCODE -notin 0, 259, 1167) {
    throw "Unable to remove the Secondo virtual input device."
}

& pnputil.exe /remove-device $audioDeviceInstanceId
if ($LASTEXITCODE -notin 0, 259, 1167) {
    throw "Unable to remove the Secondo virtual audio device."
}

$secondoDrivers = Get-WindowsDriver -Online |
    Where-Object {
        $_.ProviderName -eq 'Secondo' -and
        $_.OriginalFileName -match
            '\\Secondo(?:Idd|Input|Audio)\.inf$'
    }
foreach ($driver in $secondoDrivers) {
    & pnputil.exe /delete-driver $driver.Driver /uninstall /force
    if ($LASTEXITCODE -notin 0, 259) {
        throw "Unable to remove Secondo driver $($driver.Driver)."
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
            throw "Unable to remove the Secondo certificate from $store."
        }
    }
}

# The certificate Secondo 1.0.0 was signed with, if an upgrade left it.
foreach ($thumbprint in @('32E9EAA6416D7D5B31EF2ED6D8FC0203610E35FE')) {
    foreach ($store in 'Root', 'TrustedPublisher') {
        & certutil.exe -delstore $store $thumbprint
        if ($LASTEXITCODE -notin 0, -2146885628) {
            throw "Unable to remove an old Secondo certificate from $store."
        }
    }
}

Write-Host 'Secondo drivers removed successfully.'
