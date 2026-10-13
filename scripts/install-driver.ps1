#Requires -RunAsAdministrator

[CmdletBinding()]
param(
    [string]$StatusPath = '',
    [switch]$InstallDevelopmentAudioDriver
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
            [System.Text.UTF8Encoding]::new($false))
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
$inputDriverInf = Join-Path `
    $driverRoot `
    'input\ScreenBridgeInput.inf'
$audioDriverRoot = Join-Path $driverRoot 'audio'
$audioCertificate = Join-Path `
    $audioDriverRoot `
    'ScreenBridgeAudio.cer'
$audioDriverInf = Join-Path `
    $audioDriverRoot `
    'ScreenBridgeAudio.inf'
$deviceInstanceId = 'SWD\ScreenBridgeIdd\ScreenBridgeIdd'
$displayAgent = Join-Path `
    $projectRoot `
    'app\display-agent\ScreenBridge.DisplayAgent.exe'

if (-not (Test-Path -LiteralPath $certificate)) {
    throw "Missing ScreenBridge driver certificate: $certificate"
}
if (-not (Test-Path -LiteralPath $driverInf)) {
    throw "Missing ScreenBridge driver package: $driverInf"
}
if (-not (Test-Path -LiteralPath $inputDriverInf)) {
    throw "Missing ScreenBridge input driver package: $inputDriverInf"
}
if ($InstallDevelopmentAudioDriver) {
    if (-not (Test-Path -LiteralPath $audioCertificate)) {
        throw "Missing ScreenBridge audio driver certificate: $audioCertificate"
    }
    if (-not (Test-Path -LiteralPath $audioDriverInf)) {
        throw "Missing ScreenBridge audio driver package: $audioDriverInf"
    }
}

if (-not (Test-Path -LiteralPath $displayAgent)) {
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
        [ValidateSet(
            '--probe-adapter',
            '--ensure-adapter',
            '--probe-input',
            '--ensure-input',
            '--ensure-audio')]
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
                -Encoding UTF8 `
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
        -Raw `
        -Encoding UTF8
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

function Test-DisplayAdapterPresent {
    try {
        $device = Get-PnpDevice `
            -PresentOnly `
            -InstanceId $deviceInstanceId `
            -ErrorAction Stop
        return $null -ne $device
    }
    catch {
        return $false
    }
}

function Get-DisplayAdapterDiagnostic {
    try {
        $device = Get-PnpDevice `
            -InstanceId $deviceInstanceId `
            -ErrorAction Stop
        $problem = Get-PnpDeviceProperty `
            -InstanceId $deviceInstanceId `
            -KeyName 'DEVPKEY_Device_ProblemCode' `
            -ErrorAction SilentlyContinue
        return (
            "PnP status=$($device.Status), " +
            "present=$(Test-DisplayAdapterPresent), " +
            "problem=$($problem.Data)")
    }
    catch {
        return 'The ScreenBridge PnP device is not currently enumerated.'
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

    if (-not (Test-DisplayAdapterPresent)) {
        return $restartExitCode
    }
    try {
        $null = Disable-PnpDevice `
            -InstanceId $deviceInstanceId `
            -Confirm:$false `
            -ErrorAction Stop
        Start-Sleep -Milliseconds 750
        $null = Enable-PnpDevice `
            -InstanceId $deviceInstanceId `
            -Confirm:$false `
            -ErrorAction Stop
        return 0
    }
    catch {
        return $restartExitCode
    }
}

function Install-DriverPackage {
    param(
        [Parameter(Mandatory)]
        [string]$InfPath,
        [Parameter(Mandatory)]
        [string]$DriverName
    )

    $exitCode = Invoke-ExternalProcess `
        -FilePath 'pnputil.exe' `
        -ArgumentList @(
            '/add-driver',
            "`"$InfPath`"",
            '/install') `
        -TimeoutSeconds 120
    if ($exitCode -notin 0, 259, 1641, 3010) {
        throw "Unable to install the ScreenBridge $DriverName driver. " +
            "pnputil exited with code $exitCode."
    }
    return $exitCode
}

function Add-DriverCertificate {
    param(
        [Parameter(Mandatory)]
        [string]$CertificatePath
    )

    foreach ($store in 'Root', 'TrustedPublisher') {
        $exitCode = Invoke-ExternalProcess `
            -FilePath 'certutil.exe' `
            -ArgumentList @(
                '-addstore',
                '-f',
                $store,
                "`"$CertificatePath`"")
        if ($exitCode -ne 0) {
            throw "Unable to trust the ScreenBridge development " +
                "certificate in $store."
        }
    }
}

Add-DriverCertificate -CertificatePath $certificate
if ($InstallDevelopmentAudioDriver) {
    Add-DriverCertificate -CertificatePath $audioCertificate
}

$null = Install-DriverPackage `
    -InfPath $inputDriverInf `
    -DriverName 'input'
$inputProbe = Invoke-DisplayAgent -Mode '--probe-input'
if ($inputProbe.ExitCode -ne 0) {
    $inputProbe = Invoke-DisplayAgent -Mode '--ensure-input'
}
if ($inputProbe.ExitCode -ne 0) {
    $null = Install-DriverPackage `
        -InfPath $inputDriverInf `
        -DriverName 'input'
    $null = Invoke-ExternalProcess `
        -FilePath 'pnputil.exe' `
        -ArgumentList @('/scan-devices') `
        -TimeoutSeconds 60
    Start-Sleep -Milliseconds 1000
    $inputProbe = Invoke-DisplayAgent -Mode '--ensure-input'
}
if ($inputProbe.ExitCode -ne 0) {
    throw "The ScreenBridge virtual input driver could not be started. " +
        $inputProbe.Detail
}

if ($InstallDevelopmentAudioDriver) {
    $null = Install-DriverPackage `
        -InfPath $audioDriverInf `
        -DriverName 'virtual audio'
    $audioProbe = Invoke-DisplayAgent -Mode '--ensure-audio'
    if ($audioProbe.ExitCode -ne 0) {
        $null = Install-DriverPackage `
            -InfPath $audioDriverInf `
            -DriverName 'virtual audio'
        $null = Invoke-ExternalProcess `
            -FilePath 'pnputil.exe' `
            -ArgumentList @('/scan-devices') `
            -TimeoutSeconds 60
        Start-Sleep -Milliseconds 1000
        $audioProbe = Invoke-DisplayAgent -Mode '--ensure-audio'
    }
    if ($audioProbe.ExitCode -ne 0) {
        throw "The ScreenBridge virtual audio driver could not be started. " +
            $audioProbe.Detail
    }
}

$packagedDriverVersion = Get-DriverVersionFromInf
$installedDriverVersion = Get-InstalledDriverVersion
$existingProbe = Invoke-DisplayAgent -Mode '--probe-adapter'
if ($existingProbe.ExitCode -eq 0 -and
    $null -ne $installedDriverVersion -and
    $installedDriverVersion -ge $packagedDriverVersion) {
    Write-InstallerStatus -Message 'OK'
    Write-Host (
        "ScreenBridge display driver $installedDriverVersion is active. " +
        'Its PnP identity was preserved.')
    return
}

$driverInstallExitCode = Install-DriverPackage `
    -InfPath $driverInf `
    -DriverName 'display'
$diagnostics = [System.Collections.Generic.List[string]]::new()
$diagnostics.Add("Driver install command: $driverInstallExitCode.")

if (Test-DisplayAdapterPresent) {
    $restartExitCode = Restart-ExistingDisplayAdapter
    $diagnostics.Add("Initial restart command: $restartExitCode.")
    if ($restartExitCode -eq 0) {
        Start-Sleep -Milliseconds 1500
        $initialProbe = Invoke-DisplayAgent -Mode '--probe-adapter'
    }
    else {
        $initialProbe = Invoke-DisplayAgent -Mode '--ensure-adapter'
    }
}
else {
    $restartExitCode = 0
    $initialProbe = Invoke-DisplayAgent -Mode '--ensure-adapter'
}
$diagnostics.Add("Initial activation: $($initialProbe.Detail)")

$finalProbe = $initialProbe
if ($finalProbe.ExitCode -ne 0) {
    # The first ensure call creates the persistent software-device instance.
    # Install the staged package again now that Windows has a matching devnode,
    # then rescan and restart that same instance path.
    $rebindExitCode = Install-DriverPackage `
        -InfPath $driverInf `
        -DriverName 'display'
    $diagnostics.Add("Driver rebind command: $rebindExitCode.")
    $scanExitCode = Invoke-ExternalProcess `
        -FilePath 'pnputil.exe' `
        -ArgumentList @('/scan-devices') `
        -TimeoutSeconds 60
    $diagnostics.Add("PnP scan command: $scanExitCode.")
    Start-Sleep -Milliseconds 1500

    $restartExitCode = Restart-ExistingDisplayAdapter
    $diagnostics.Add("Recovery restart command: $restartExitCode.")
    if ($restartExitCode -eq 0) {
        Start-Sleep -Milliseconds 1500
        $finalProbe = Invoke-DisplayAgent -Mode '--probe-adapter'
    }
    else {
        # Exit code 1167 means that the old devnode is disconnected. Calling
        # SwDeviceCreate with the same instance ID reclaims the persistent
        # software device without assigning a different PnP identity.
        $finalProbe = Invoke-DisplayAgent -Mode '--ensure-adapter'
    }
    $diagnostics.Add("Recovery activation: $($finalProbe.Detail)")
}

if ($finalProbe.ExitCode -ne 0) {
    $lastEnsure = Invoke-DisplayAgent -Mode '--ensure-adapter'
    $diagnostics.Add("Final activation: $($lastEnsure.Detail)")
    if ($lastEnsure.ExitCode -eq 0) {
        $finalProbe = $lastEnsure
    }
}

if ($finalProbe.ExitCode -ne 0) {
    $diagnostics.Add((Get-DisplayAdapterDiagnostic))
    throw "The ScreenBridge driver package was staged, but the display " +
        "adapter could not be started. " +
        ($diagnostics -join ' ')
}

Write-InstallerStatus -Message 'OK'
Write-Host 'ScreenBridge display driver installed successfully.'
