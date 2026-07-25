#Requires -RunAsAdministrator

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path $PSScriptRoot -Parent
$driverRoot = Join-Path $projectRoot 'driver'
$certificate = Join-Path $driverRoot 'ScreenBridgeIdd.cer'
$driverInf = Join-Path $driverRoot 'ScreenBridgeIdd.inf'
$driverStoreRoot = Join-Path $env:SystemRoot `
    'System32\DriverStore\FileRepository'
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

function Invoke-ExternalProcess {
    param(
        [Parameter(Mandatory)]
        [string]$FilePath,
        [string[]]$ArgumentList,
        [int]$TimeoutSeconds = 30
    )

    $process = Start-Process `
        -FilePath $FilePath `
        -ArgumentList $ArgumentList `
        -WindowStyle Hidden `
        -PassThru
    try {
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            Stop-Process -Id $process.Id -Force `
                -ErrorAction SilentlyContinue
            $process.WaitForExit()
            throw "$FilePath timed out."
        }
        return $process.ExitCode
    }
    finally {
        $process.Dispose()
    }
}

# The Driver Store is the stable source of truth for whether pnputil needs to
# run. Routine upgrades must not reinstall an existing package because doing
# so recreates monitor PnP identities. The bounded display-agent check below
# only opens an existing adapter, or creates the persistent adapter when the
# package was staged by an earlier interrupted installation.
$installedDriverPackage = Get-ChildItem `
    -LiteralPath $driverStoreRoot `
    -Directory `
    -Filter 'screenbridgeidd.inf_*' `
    -ErrorAction SilentlyContinue |
    Where-Object {
        Test-Path -LiteralPath (
            Join-Path $_.FullName 'ScreenBridgeIdd.inf')
    } |
    Select-Object -First 1
if ($null -ne $installedDriverPackage) {
    if ((Invoke-ExternalProcess `
            -FilePath $displayAgent `
            -ArgumentList '--ensure-adapter') -ne 0) {
        throw "The installed ScreenBridge display driver could not be started."
    }
    Write-Host 'The existing ScreenBridge display driver is active.'
    return
}

if ((Invoke-ExternalProcess `
        -FilePath 'certutil.exe' `
        -ArgumentList @(
            '-addstore',
            '-f',
            'Root',
            "`"$certificate`"")) -ne 0) {
    throw "Unable to trust the ScreenBridge development certificate."
}

if ((Invoke-ExternalProcess `
        -FilePath 'certutil.exe' `
        -ArgumentList @(
            '-addstore',
            '-f',
            'TrustedPublisher',
            "`"$certificate`"")) -ne 0) {
    throw "Unable to add the ScreenBridge development certificate as a trusted publisher."
}

$driverInstallExitCode = Invoke-ExternalProcess `
    -FilePath 'pnputil.exe' `
    -ArgumentList @(
        '/add-driver',
        "`"$driverInf`"",
        '/install') `
    -TimeoutSeconds 120
if ($driverInstallExitCode -notin 0, 259) {
    throw "Unable to install the ScreenBridge display driver."
}

if ((Invoke-ExternalProcess `
        -FilePath $displayAgent `
        -ArgumentList '--ensure-adapter') -ne 0) {
    throw "Unable to create the persistent ScreenBridge display adapter."
}

Write-Host 'ScreenBridge display driver installed successfully.'
