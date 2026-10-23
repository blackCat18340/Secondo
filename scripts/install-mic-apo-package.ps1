[CmdletBinding()]
param(
    [ValidateSet('Status', 'Enable', 'Install', 'Remove', 'Disable')]
    [string]$Action = 'Status',
    [string]$StagingDirectory = 'artifacts/mic-apo-package',
    [string]$CertificateSubject = 'CN=ScreenBridge MicApo Test'
)
$ErrorActionPreference = 'Stop'

# Recovery only for the historical driver-package prototype. New audio
# installations use ScreenBridge Setup and the original-microphone service.
# Status is read-only; Remove and Disable retain their recovery behavior.

$apoRoot = Split-Path -Parent $PSScriptRoot
$apoStaging = [IO.Path]::GetFullPath((Join-Path $apoRoot $StagingDirectory))
$apoCatalog = Join-Path $apoStaging 'screenbridge.micapo.cat'
$apoHardwareId = 'SWC\VEN_SBRG&AUDIO_EFFECTPACK_MICPROBE'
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

# Retain Remove/Disable only for recovery of the historical prototype. Its
# global registration had no parent extension and was never a load pass.
if ($Action -in @('Enable','Install')) {
    throw 'This legacy installer is superseded. Use ScreenBridge Setup to install the original-microphone audio service.'
}

Require-Administrator
$apoJournal = Read-PackageJournal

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
