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
            [System.Text.Encoding]::Default)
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
    param(
        [ValidateSet('--probe-adapter', '--ensure-adapter')]
        [string]$Mode
    )

    $agentStatusPath = Join-Path `
        ([System.IO.Path]::GetTempPath()) `
        ("ScreenBridge-display-agent-{0}.txt" -f (
            [System.Guid]::NewGuid().ToString('N')))
    try {
        $exitCode = Invoke-ExternalProcess `
            -FilePath $displayAgent `
            -ArgumentList @(
                $Mode,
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

function Get-DriverVersionFromInf {
    [string]$contents = Get-Content `
        -LiteralPath $driverInf `
        -Raw
    [System.Text.RegularExpressions.Match]$match =
        [System.Text.RegularExpressions.Regex]::Match(
            $contents,
            '(?im)^\s*DriverVer\s*=\s*[^,]+,\s*([0-9.]+)\s*$')
    if (-not $match.Success) {
        throw "Unable to read DriverVer from $driverInf"
    }
    return [System.Version]$match.Groups[1].Value
}

function Get-InstalledDriverVersion {
    try {
        $property = Get-PnpDeviceProperty `
            -InstanceId $deviceInstanceId `
            -KeyName 'DEVPKEY_Device_DriverVersion' `
            -ErrorAction Stop
        if ($null -eq $property.Data -or
            [string]::IsNullOrWhiteSpace(
                [string]$property.Data)) {
            return $null
        }
        return [System.Version]([string]$property.Data)
    }
    catch {
        return $null
    }
}

function Restart-ExistingDisplayAdapter {
    $restartExitCode = Invoke-ExternalProcess `
        -FilePath 'pnputil.exe' `
        -ArgumentList @(
            '/restart-device',
            "`"$deviceInstanceId`"") `
        -TimeoutSeconds 60
    if ($restartExitCode -eq 0) {
        return $restartExitCode
    }

    try {
        Disable-PnpDevice `
            -InstanceId $deviceInstanceId `
            -Confirm:$false `
            -ErrorAction Stop
        Start-Sleep -Milliseconds 750
        Enable-PnpDevice `
            -InstanceId $deviceInstanceId `
            -Confirm:$false `
            -ErrorAction Stop
        return 0
    }
    catch {
        throw "Unable to restart the existing ScreenBridge display " +
            "adapter without replacing its PnP identity. " +
            "pnputil exited with code $restartExitCode. " +
            $_.Exception.Message
    }
}

$packagedDriverVersion = Get-DriverVersionFromInf
$installedDriverVersion = Get-InstalledDriverVersion
$adapterAlreadyExists = $null -ne $installedDriverVersion
$existingProbe = Invoke-DisplayAgent -Mode '--probe-adapter'
if ($existingProbe.ExitCode -eq 0 -and
    $adapterAlreadyExists -and
    $installedDriverVersion -ge $packagedDriverVersion) {
    Write-InstallerStatus -Message 'OK'
    Write-Host (
        "ScreenBridge display driver $installedDriverVersion is active. " +
        'Its PnP identity was preserved.')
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
if ($driverInstallExitCode -notin 0, 259, 1641, 3010) {
    throw "Unable to install the ScreenBridge display driver. " +
        "pnputil exited with code $driverInstallExitCode."
}

if ($adapterAlreadyExists) {
    $restartExitCode = Restart-ExistingDisplayAdapter
    Start-Sleep -Milliseconds 1500
    $initialProbe = Invoke-DisplayAgent -Mode '--probe-adapter'
}
else {
    $restartExitCode = 0
    $initialProbe = Invoke-DisplayAgent -Mode '--ensure-adapter'
}

if ($initialProbe.ExitCode -ne 0 -and $adapterAlreadyExists) {
    $restartExitCode = Restart-ExistingDisplayAdapter
    Start-Sleep -Milliseconds 1500
    $finalProbe = Invoke-DisplayAgent -Mode '--probe-adapter'
}
else {
    $finalProbe = $initialProbe
}

if ($finalProbe.ExitCode -ne 0) {
    throw "The ScreenBridge driver package was staged, but the display " +
        "adapter could not be started. " +
        "Initial probe: $($initialProbe.Detail) " +
        "Restart command: $restartExitCode. " +
        "Final probe: $($finalProbe.Detail)"
}

Write-InstallerStatus -Message 'OK'
Write-Host 'ScreenBridge display driver installed successfully.'
