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
$certificate = Join-Path $driverRoot 'SecondoIdd.cer'
$driverInf = Join-Path $driverRoot 'SecondoIdd.inf'
$inputDriverInf = Join-Path `
    $driverRoot `
    'input\SecondoInput.inf'
$deviceInstanceId = 'SWD\SecondoIdd\SecondoIdd'
$displayAgent = Join-Path `
    $projectRoot `
    'app\display-agent\Secondo.DisplayAgent.exe'

if (-not (Test-Path -LiteralPath $certificate)) {
    throw "Missing Secondo driver certificate: $certificate"
}
if (-not (Test-Path -LiteralPath $driverInf)) {
    throw "Missing Secondo driver package: $driverInf"
}
if (-not (Test-Path -LiteralPath $inputDriverInf)) {
    throw "Missing Secondo input driver package: $inputDriverInf"
}
if (-not (Test-Path -LiteralPath $displayAgent)) {
    throw "Missing Secondo display agent: $displayAgent"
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
            '--ensure-input')]
        [string]$Mode
    )

    $agentStatusPath = Join-Path `
        ([System.IO.Path]::GetTempPath()) `
        ("Secondo-display-agent-{0}.txt" -f (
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
        return 'The Secondo PnP device is not currently enumerated.'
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
    $disabled = $false
    try {
        $null = Disable-PnpDevice `
            -InstanceId $deviceInstanceId `
            -Confirm:$false `
            -ErrorAction Stop
        $disabled = $true
        Start-Sleep -Milliseconds 750
    }
    catch {
    }
    # Enable even when the disable failed: a device that is waiting for a
    # reboot reports the disable as failed but still comes up disabled after
    # the reboot, unless it is enabled again here.
    try {
        $null = Enable-PnpDevice `
            -InstanceId $deviceInstanceId `
            -Confirm:$false `
            -ErrorAction Stop
    }
    catch {
        return $restartExitCode
    }
    if ($disabled) {
        return 0
    }
    return $restartExitCode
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
        throw "Unable to install the Secondo $DriverName driver. " +
            "pnputil exited with code $exitCode."
    }
    return $exitCode
}

# Secondo 1.0.0 shipped its drivers test-signed with the WDK's default
# certificate, named after the Windows account that built them. Later builds
# are signed with Secondo's own, so the old one is trusted no longer.
$legacyDriverCertificates = @('32E9EAA6416D7D5B31EF2ED6D8FC0203610E35FE')

function Remove-LegacyDriverCertificates {
    foreach ($thumbprint in $legacyDriverCertificates) {
        foreach ($store in 'Root', 'TrustedPublisher') {
            $exitCode = Invoke-ExternalProcess `
                -FilePath 'certutil.exe' `
                -ArgumentList @('-delstore', $store, $thumbprint)
            # CRYPT_E_NOT_FOUND: this computer never had it.
            if ($exitCode -notin 0, -2146885628) {
                throw "Unable to remove an old Secondo certificate from $store."
            }
        }
    }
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
            throw "Unable to trust the Secondo development " +
                "certificate in $store."
        }
    }
}

Add-DriverCertificate -CertificatePath $certificate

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
    throw "The Secondo virtual input driver could not be started. " +
        $inputProbe.Detail
}

$packagedDriverVersion = Get-DriverVersionFromInf
$installedDriverVersion = Get-InstalledDriverVersion
$existingProbe = Invoke-DisplayAgent -Mode '--probe-adapter'
if ($existingProbe.ExitCode -eq 0 -and
    $null -ne $installedDriverVersion -and
    $installedDriverVersion -ge $packagedDriverVersion) {
    Write-InstallerStatus -Message 'OK'
    Write-Host (
        "Secondo display driver $installedDriverVersion is active. " +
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
    throw "The Secondo driver package was staged, but the display " +
        "adapter could not be started. " +
        ($diagnostics -join ' ')
}

# Only now, with the drivers signed by the new certificate in place.
Remove-LegacyDriverCertificates

Write-InstallerStatus -Message 'OK'
Write-Host 'Secondo display driver installed successfully.'
