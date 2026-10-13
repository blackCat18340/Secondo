# Uses the same installer as a user download, then verifies every packaged file.
[CmdletBinding()]
param(
    [string]$Installer = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/installer/ScreenBridge-0.8.1-win-x64-setup.exe'),
    [string]$Package = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/ScreenBridge'),
    [string]$Installed = 'C:\Program Files\ScreenBridge',
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'delivery-integrity.ps1')
$installerPath = [IO.Path]::GetFullPath($Installer)
$manifestPath = Join-Path $Package 'package-manifest.json'
$manifest = Test-ScreenBridgePackageManifest $Package $manifestPath
$receipt = Get-Content -LiteralPath ($installerPath + '.json') -Raw -Encoding utf8 | ConvertFrom-Json
if ($receipt.ContractGate -ne 'Pass' -or $receipt.BuildId -ne $manifest.BuildId -or
    $receipt.PackageManifestSha256 -ne (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash -or
    $receipt.Sha256 -ne (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash) {
    throw 'Installer, receipt, and package do not describe the same build.'
}
if (-not $VerifyOnly) {
    # The installer owns process shutdown, driver setup, and UAC. No /MIR or
    # broad process termination against unrelated ScreenBridge processes.
    $setup = Start-Process -FilePath $installerPath -ArgumentList @('/NORESTART') -Wait -PassThru
    if ($setup.ExitCode -ne 0) { throw "Setup exited with code $($setup.ExitCode). Installation is not verified." }
}
$installedManifest = Join-Path $Installed 'package-manifest.json'
if (-not (Test-Path -LiteralPath $installedManifest) -or
    (Get-FileHash -LiteralPath $installedManifest -Algorithm SHA256).Hash -ne
    (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash) {
    throw 'Installed build receipt is missing or differs from the expected build.'
}
$verified = Test-ScreenBridgePackageManifest $Installed $manifestPath -Installed
Write-Output "Verified installed build: $($verified.BuildId)"
