[CmdletBinding()]
param(
    [ValidateSet('Status', 'Enable', 'Install', 'Remove', 'Disable')]
    [string]$Action = 'Status',
    [string]$StagingDirectory = 'artifacts/mic-apo-package',
    [string]$CertificateSubject = 'CN=ScreenBridge MicApo Test'
)
$ErrorActionPreference = 'Stop'

# Installing the probe the way Windows 11 actually attaches an APO.
#
# Four trials wrote the legacy effect CLSIDs straight into the endpoint's
# FxProperties, restarted the endpoint, then restarted the audio service so
# the graph was rebuilt from scratch -- and audiodg never once called
# CoCreateInstance on the class. Code Integrity never saw the DLL either:
# 388 events covering every trial, no mention of it, while it blocked an
# unrelated DLL 194 times in the same window. Nothing was refusing the
# file. Nothing was asking for it.
#
# Every APO that does load here is a software component of setup class
# AudioProcessingObject, installed from an INF, with its DLL in System32:
#
#   SWC\VEN_MSFT&AUDIO_EFFECTPACK_VOICECLARITY   oem175.inf   Voice Clarity
#   SWC\VEN_THX&CID_THXAPO                       oem188.inf   THX
#
# A driver package needs a signed catalog to install, so on a development
# machine that means a self-signed catalog plus test signing. That proves
# the probe on this machine and nowhere else: shipping to anyone else needs
# an attestation-signed package, which is the part that costs money.
#
# Run in order, elevated:
#   Enable   -> trust the test certificate, turn test signing on, reboot
#   Install  -> add the driver package, check the component came up
#   Remove   -> take the package back out
#   Disable  -> untrust the certificate, turn test signing off, reboot
#
# Status needs no elevation and changes nothing.

$apoRoot = Split-Path -Parent $PSScriptRoot
$apoStaging = [IO.Path]::GetFullPath((Join-Path $apoRoot $StagingDirectory))
$apoInf = Join-Path $apoStaging 'ScreenBridge.MicApo.inf'
$apoCatalog = Join-Path $apoStaging 'screenbridge.micapo.cat'
$apoDll = Join-Path $apoStaging 'ScreenBridge.MicApo.dll'
$apoHardwareId = 'SWC\VEN_SBRG&AUDIO_EFFECTPACK_MICPROBE'
$apoClassGuid = '{5989fce8-9cd0-467d-8a6a-5419e31529d4}'
$apoClsid = '{E892F20B-A0FE-4292-B5D6-7E4C322976A1}'
$apoJournalFile = Join-Path $apoStaging 'package-journal.json'

function Require-Administrator {
    $apoIdentity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not ([Security.Principal.WindowsPrincipal]::new($apoIdentity)).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'This action needs an elevated PowerShell session. Status does not.'
    }
}
function Read-PackageJournal {
    if (-not (Test-Path -LiteralPath $apoJournalFile)) {
        return [ordered]@{ CertificateTrusted = $false; TestSigningEnabled = $false
            PublishedInf = ''; Thumbprint = '' }
    }
    return Get-Content -LiteralPath $apoJournalFile -Raw -Encoding UTF8 | ConvertFrom-Json
}
function Save-PackageJournal($Value) {
    [IO.File]::WriteAllText($apoJournalFile, ($Value | ConvertTo-Json -Depth 6),
        [Text.UTF8Encoding]::new($false))
}
function Get-TestSigning {
    # bcdedit needs elevation even to read, and it prints nothing for this
    # setting when it is off -- so a plain false would mean both "off" and
    # "not allowed to look", and Status run normally after a reboot would
    # confidently report the wrong thing. $null says it could not be read.
    $apoBoot = & bcdedit.exe /enum '{current}' 2>$null
    if ($LASTEXITCODE -ne 0) { return $null }
    return [bool]($apoBoot | Select-String -Pattern '^\s*testsigning\s+Yes' -Quiet)
}
function Get-InstalledComponent {
    $apoEnum = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey(
        'SYSTEM\CurrentControlSet\Enum\SWD\DRIVERENUM')
    if (-not $apoEnum) { return $null }
    try {
        foreach ($apoName in $apoEnum.GetSubKeyNames()) {
            $apoDevice = $apoEnum.OpenSubKey($apoName)
            try {
                if ([string]$apoDevice.GetValue('HardwareID') -like "*AUDIO_EFFECTPACK_MICPROBE*" -or
                    @($apoDevice.GetValue('HardwareID')) -contains $apoHardwareId) {
                    return $apoName
                }
            } finally { $apoDevice.Dispose() }
        }
    } finally { $apoEnum.Dispose() }
    return $null
}
function Show-Status {
    $apoJournal = Read-PackageJournal
    [pscustomobject]@{
        CatalogSignature   = if (Test-Path -LiteralPath $apoCatalog) {
                                 (Get-AuthenticodeSignature -LiteralPath $apoCatalog).Status.ToString()
                             } else { 'catalog missing' }
        CertificateTrusted = [bool](Get-ChildItem Cert:\LocalMachine\Root -ErrorAction SilentlyContinue |
                                 Where-Object { $_.Subject -eq $CertificateSubject })
        TestSigningEnabled = Get-TestSigning
        PackageInstalled   = [bool](Get-InstalledComponent)
        ComponentInstance  = Get-InstalledComponent
        DllInSystem32      = Test-Path -LiteralPath (Join-Path $env:SystemRoot 'System32\ScreenBridge.MicApo.dll')
        ApoRegistered      = [bool][Microsoft.Win32.Registry]::ClassesRoot.OpenSubKey(
                                 'AudioEngine\AudioProcessingObjects\' + $apoClsid)
        PublishedInf       = $apoJournal.PublishedInf
    }
}

if ($Action -eq 'Status') { Show-Status | Format-List; return }

Require-Administrator
$apoJournal = Read-PackageJournal

if ($Action -eq 'Enable') {
    foreach ($apoRequired in @($apoInf, $apoCatalog, $apoDll)) {
        if (-not (Test-Path -LiteralPath $apoRequired)) {
            throw "Missing $apoRequired. Run scripts/build-mic-apo-probe.ps1 and stage the package first."
        }
    }
    $apoCert = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Subject -eq $CertificateSubject } | Select-Object -First 1
    if (-not $apoCert) { throw "No signing certificate named $CertificateSubject was found." }
    # Trusted Root makes the catalog verify; Trusted Publisher stops the
    # driver installation prompting about an unknown publisher.
    $apoStore = [Security.Cryptography.X509Certificates.X509Store]::new('Root', 'LocalMachine')
    $apoStore.Open('ReadWrite'); try { $apoStore.Add($apoCert) } finally { $apoStore.Close() }
    $apoStore = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPublisher', 'LocalMachine')
    $apoStore.Open('ReadWrite'); try { $apoStore.Add($apoCert) } finally { $apoStore.Close() }
    $apoJournal.CertificateTrusted = $true
    $apoJournal.Thumbprint = $apoCert.Thumbprint
    Save-PackageJournal $apoJournal

    & bcdedit.exe /set '{current}' testsigning on
    if ($LASTEXITCODE -ne 0) { throw 'Could not turn test signing on.' }
    $apoJournal.TestSigningEnabled = $true
    Save-PackageJournal $apoJournal

    Write-Output 'Certificate trusted and test signing requested.'
    Write-Output 'Reboot, then run: install-mic-apo-package.ps1 -Action Install'
    Write-Output 'The desktop will show a test mode watermark until Disable.'
    return
}

if ($Action -eq 'Install') {
    if (-not (Get-TestSigning)) {
        throw 'Test signing is not active yet. Run Enable, reboot, then Install.'
    }
    if ((Get-AuthenticodeSignature -LiteralPath $apoCatalog).Status -ne 'Valid') {
        throw 'The catalog does not verify even with the certificate trusted; re-sign it.'
    }
    & pnputil.exe /add-driver $apoInf /install
    if ($LASTEXITCODE -ne 0) { throw "pnputil refused the package: $LASTEXITCODE" }
    # pnputil names the copy it keeps; Remove needs that name, not ours.
    $apoPublished = (& pnputil.exe /enum-drivers | Select-String -Pattern 'Published Name|Original Name' -Context 0,1 |
        Out-String) -split "`r?`n" | Where-Object { $_ -match 'ScreenBridge\.MicApo\.inf' }
    $apoList = & pnputil.exe /enum-drivers
    $apoCurrent = ''
    foreach ($apoLine in $apoList) {
        if ($apoLine -match 'Published Name\s*:\s*(oem\d+\.inf)') { $apoCurrent = $Matches[1] }
        if ($apoLine -match 'Original Name\s*:\s*ScreenBridge\.MicApo\.inf' -and $apoCurrent) {
            $apoJournal.PublishedInf = $apoCurrent; break
        }
    }
    Save-PackageJournal $apoJournal
    Write-Output 'Package installed.'
    Show-Status | Format-List
    Write-Output 'Next: attach it to an endpoint and run the trial:'
    Write-Output '  test-mic-apo-device.ps1 -Action Prepare -UseEffectPackage -EndpointId ... -SnapshotPath ...'
    return
}

if ($Action -eq 'Remove') {
    $apoInstance = Get-InstalledComponent
    if ($apoInstance) {
        & pnputil.exe /remove-device ('SWD\DRIVERENUM\' + $apoInstance)
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not remove the component device: $LASTEXITCODE" }
    }
    if ($apoJournal.PublishedInf) {
        & pnputil.exe /delete-driver $apoJournal.PublishedInf /uninstall /force
        if ($LASTEXITCODE -ne 0) { Write-Warning "Could not delete the driver package: $LASTEXITCODE" }
        else { $apoJournal.PublishedInf = ''; Save-PackageJournal $apoJournal }
    }
    Write-Output 'Package removed.'
    Show-Status | Format-List
    return
}

if ($Action -eq 'Disable') {
    if (Get-InstalledComponent) {
        throw 'The package is still installed. Run Remove before turning test signing off.'
    }
    & bcdedit.exe /set '{current}' testsigning off
    if ($LASTEXITCODE -ne 0) { throw 'Could not turn test signing off.' }
    $apoJournal.TestSigningEnabled = $false
    foreach ($apoStoreName in @('Root', 'TrustedPublisher')) {
        $apoStore = [Security.Cryptography.X509Certificates.X509Store]::new($apoStoreName, 'LocalMachine')
        $apoStore.Open('ReadWrite')
        try {
            foreach ($apoFound in @($apoStore.Certificates | Where-Object { $_.Subject -eq $CertificateSubject })) {
                $apoStore.Remove($apoFound)
            }
        } finally { $apoStore.Close() }
    }
    $apoJournal.CertificateTrusted = $false
    Save-PackageJournal $apoJournal
    Write-Output 'Test signing turned off and the certificate untrusted. Reboot to finish.'
    return
}
