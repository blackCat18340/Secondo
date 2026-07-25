#Requires -RunAsAdministrator

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$driverRoot = Join-Path $projectRoot 'driver'
$certificate = Join-Path $driverRoot 'ScreenBridgeIdd.cer'
$driverInf = Join-Path $driverRoot 'ScreenBridgeIdd.inf'
$displayAgent = @(
    (Join-Path $projectRoot 'app\ScreenBridge.DisplayAgent.exe'),
    (Join-Path $projectRoot 'ScreenBridge.DisplayAgent.exe')
) | Where-Object {
    Test-Path -LiteralPath $_
} | Select-Object -First 1

if (-not (Test-Path -LiteralPath $certificate)) {
    throw "Missing ScreenBridge driver certificate: $certificate"
}
if (-not (Test-Path -LiteralPath $driverInf)) {
    throw "Missing ScreenBridge driver package: $driverInf"
}

if ([string]::IsNullOrWhiteSpace($displayAgent)) {
    throw "Missing ScreenBridge display agent: $displayAgent"
}

function Invoke-DisplayAgent {
    param(
        [Parameter(Mandatory)]
        [string]$Mode
    )

    $process = Start-Process `
        -FilePath $displayAgent `
        -ArgumentList $Mode `
        -WindowStyle Hidden `
        -Wait `
        -PassThru
    return $process.ExitCode
}

# A working control interface proves that the installed driver and persistent
# adapter are already usable. Routine application upgrades must not call
# pnputil in this state: updating or restarting an active indirect-display
# driver creates new monitor device instances and breaks applications that
# remember displays by their PnP identity.
if ((Invoke-DisplayAgent -Mode '--probe-adapter') -eq 0) {
    Write-Host 'The existing ScreenBridge display driver is already active.'
    return
}

& certutil.exe -addstore -f Root $certificate
if ($LASTEXITCODE -ne 0) {
    throw "Unable to trust the ScreenBridge development certificate."
}

& certutil.exe -addstore -f TrustedPublisher $certificate
if ($LASTEXITCODE -ne 0) {
    throw "Unable to add the ScreenBridge development certificate as a trusted publisher."
}

& pnputil.exe /add-driver $driverInf /install
$driverInstallExitCode = $LASTEXITCODE
if ($driverInstallExitCode -notin 0, 259) {
    throw "Unable to install the ScreenBridge display driver."
}

if ((Invoke-DisplayAgent -Mode '--ensure-adapter') -ne 0) {
    throw "Unable to create the persistent ScreenBridge display adapter."
}

Write-Host 'ScreenBridge display driver installed successfully.'
