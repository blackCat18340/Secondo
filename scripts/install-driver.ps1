#Requires -RunAsAdministrator

[CmdletBinding()]
param(
    [string]$StatusPath = ''
)

$ErrorActionPreference = 'Stop'

function Write-InstallerStatus {
    param([string]$Message)

    if ([string]::IsNullOrWhiteSpace($StatusPath)) {
        return
    }
    try {
        [System.IO.File]::WriteAllText(
            $StatusPath,
            $Message,
            [System.Text.Encoding]::Unicode)
    }
    catch {
    }
}

trap {
    Write-InstallerStatus -Message (
        'ERROR: ' + $_.Exception.Message)
    exit 1
}

$projectRoot = Split-Path $PSScriptRoot -Parent
$driverRoot = Join-Path $projectRoot 'driver'
$certificate = Join-Path $driverRoot 'ScreenBridgeIdd.cer'
$driverInf = Join-Path $driverRoot 'ScreenBridgeIdd.inf'
$deviceInstanceId = 'SWD\ScreenBridgeIdd\ScreenBridgeIdd'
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

function Invoke-DisplayAgent {
    $agentStatusPath = Join-Path `
        ([System.IO.Path]::GetTempPath()) `
        ("ScreenBridge-display-agent-{0}.txt" -f (
            [System.Guid]::NewGuid().ToString('N')))
    try {
        $exitCode = Invoke-ExternalProcess `
            -FilePath $displayAgent `
            -ArgumentList @(
                '--ensure-adapter',
                '--status-file',
                "`"$agentStatusPath`"") `
            -TimeoutSeconds 90
        $detail = if (Test-Path -LiteralPath $agentStatusPath) {
            [string]$agentStatus = Get-Content `
                -LiteralPath $agentStatusPath `
                -Raw `
                -ErrorAction SilentlyContinue
            if ([string]::IsNullOrWhiteSpace($agentStatus)) {
                'The display agent returned an empty diagnostic status.'
            }
            else {
                $agentStatus.Trim()
            }
        }
        else {
            'The display agent did not return diagnostic details.'
        }
        return [pscustomobject]@{
            ExitCode = $exitCode
            Detail = $detail
        }
    }
    catch {
        return [pscustomobject]@{
            ExitCode = -1
            Detail = $_.Exception.Message
        }
    }
    finally {
        Remove-Item `
            -LiteralPath $agentStatusPath `
            -Force `
            -ErrorAction SilentlyContinue
    }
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
if ($driverInstallExitCode -notin 0, 259, 1641, 3010) {
    throw "Unable to install the ScreenBridge display driver. " +
        "pnputil exited with code $driverInstallExitCode."
}

$initialProbe = Invoke-DisplayAgent
if ($initialProbe.ExitCode -ne 0) {
    $restartExitCode = Invoke-ExternalProcess `
        -FilePath 'pnputil.exe' `
        -ArgumentList @(
            '/restart-device',
            "`"$deviceInstanceId`"") `
        -TimeoutSeconds 60
    Start-Sleep -Milliseconds 1500
    $restartProbe = Invoke-DisplayAgent
}
else {
    $restartExitCode = 0
    $restartProbe = $initialProbe
}

if ($restartProbe.ExitCode -ne 0) {
    $removeExitCode = Invoke-ExternalProcess `
        -FilePath 'pnputil.exe' `
        -ArgumentList @(
            '/remove-device',
            "`"$deviceInstanceId`"") `
        -TimeoutSeconds 60
    Start-Sleep -Milliseconds 1500
    $recreateProbe = Invoke-DisplayAgent
}
else {
    $removeExitCode = 0
    $recreateProbe = $restartProbe
}

if ($recreateProbe.ExitCode -ne 0) {
    throw "The ScreenBridge driver package was staged, but the display " +
        "adapter could not be started. " +
        "Initial probe: $($initialProbe.Detail) " +
        "Restart command: $restartExitCode. " +
        "Restart probe: $($restartProbe.Detail) " +
        "Remove command: $removeExitCode. " +
        "Recreate probe: $($recreateProbe.Detail)"
}

Write-InstallerStatus -Message 'OK'
Write-Host 'ScreenBridge display driver installed successfully.'
