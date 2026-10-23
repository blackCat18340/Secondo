[CmdletBinding()]
param([Parameter(Mandatory)][string]$JournalPath,[switch]$RepairFifineUsb)
$ErrorActionPreference='Stop'
$apoIdentity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($apoIdentity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Component recovery needs elevation.' }
$apoJournal=Get-Content -LiteralPath $JournalPath -Raw -Encoding UTF8 | ConvertFrom-Json
$apoOutput=Split-Path -Parent ([IO.Path]::GetFullPath($JournalPath))
$apoManifest=Get-Content -LiteralPath (Join-Path $apoJournal.PackageDirectory 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($apoJournal.Schema -ne 1 -or $apoManifest.Schema -ne 1 -or $apoJournal.CertificateThumbprint -ne $apoManifest.CertificateThumbprint -or
    $apoManifest.ClassId -ne '{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}') { throw 'Recovery identity mismatch.' }
$apoEndpointJournal=Join-Path $apoOutput 'endpoint/trial-journal.jsonl'
if (Test-Path -LiteralPath $apoEndpointJournal) {
    $apoEndpointState=Get-Content -LiteralPath $apoEndpointJournal -Encoding UTF8 | Select-Object -Last 1 | ConvertFrom-Json
    if (-not $apoEndpointState.Restored) { & (Join-Path $PSScriptRoot 'test-mic-apo-device.ps1') -Action Restore -SnapshotPath (Join-Path $apoOutput 'endpoint/fifine-snapshot.json') }
}
$apoInfNames=@('ScreenBridge.MicApo.inf','ScreenBridge.MicApo.Extension.inf')
function Find-RecoveryPackages { @(Get-WindowsDriver -Online | Where-Object { [IO.Path]::GetFileName($_.OriginalFileName) -iin $apoInfNames }) }
$apoRebootRequired=$false
$apoErrors=[Collections.Generic.List[string]]::new()
foreach ($apoDriver in @(Find-RecoveryPackages | Sort-Object { if ([IO.Path]::GetFileName($_.OriginalFileName) -ieq $apoInfNames[1]) {0} else {1} })) {
    try {
        $apoExpected=@($apoManifest.Files | Where-Object Name -ieq ([IO.Path]::GetFileName($apoDriver.OriginalFileName)))[0]
        if (-not $apoExpected -or $apoDriver.Driver -notmatch '^oem\d+\.inf$' -or
            (Get-FileHash -LiteralPath $apoDriver.OriginalFileName -Algorithm SHA256).Hash -ne $apoExpected.Sha256) { throw 'Refusing to remove a driver that differs from the trial package.' }
        & pnputil.exe /delete-driver $apoDriver.Driver /uninstall | Tee-Object -FilePath (Join-Path $apoOutput ('recovery-remove-' + $apoDriver.Driver + '.txt'))
        $apoExit=$LASTEXITCODE
        if ($apoExit -eq 3010) { $apoRebootRequired=$true }
        elseif ($apoExit -ne 0) { throw ('Package removal failed: ' + $apoExit + ', ' + $apoDriver.Driver) }
    } catch { $apoErrors.Add($_.Exception.Message) }
}
$apoPackagesRemain=@(Find-RecoveryPackages)
$apoTrustRestored=$false
if ($apoPackagesRemain.Count -eq 0) {
    try {
        foreach ($apoStoreName in $apoJournal.CertificateStoresAdded) {
            if ($apoStoreName -notin @('Root','TrustedPublisher')) { throw 'Unexpected certificate store.' }
            $apoStore=[Security.Cryptography.X509Certificates.X509Store]::new($apoStoreName,'LocalMachine')
            $apoStore.Open('ReadWrite')
            try { foreach ($apoCertificate in @($apoStore.Certificates | Where-Object Thumbprint -eq $apoJournal.CertificateThumbprint)) { $apoStore.Remove($apoCertificate) } }
            finally { $apoStore.Close() }
            if (Test-Path -LiteralPath ('Cert:\LocalMachine\' + $apoStoreName + '\' + $apoJournal.CertificateThumbprint)) { throw 'Development certificate remains trusted.' }
        }
        $apoTrustRestored=$true
    } catch { $apoErrors.Add($_.Exception.Message) }
}
$apoProbe=Join-Path (Split-Path -Parent $PSScriptRoot) 'windows/tests/ScreenBridge.MicApoProbe/bin/x64/Release/ScreenBridge.MicApoProbe.exe'
$apoRepairBefore=$null
$apoRepairAfter=$null
$apoUsbRestartExit=$null
if ($RepairFifineUsb -and $apoPackagesRemain.Count -eq 0) {
    try {
        $apoRepairBefore=(Get-PnpDeviceProperty -InstanceId $apoJournal.MediaDeviceInstanceId -KeyName DEVPKEY_Device_ProblemCode).Data
        if ($apoRepairBefore -eq 10) {
            $apoHardware=(Get-PnpDeviceProperty -InstanceId $apoJournal.MediaDeviceInstanceId -KeyName DEVPKEY_Device_HardwareIds).Data
            $apoUsbParent=(Get-PnpDeviceProperty -InstanceId $apoJournal.MediaDeviceInstanceId -KeyName DEVPKEY_Device_Parent).Data
            if ($apoHardware -notcontains 'USB\VID_3142&PID_0688&MI_00' -or $apoUsbParent -notmatch '^USB\\VID_3142&PID_0688\\[^\\]+$') { throw 'Refusing to restart an unverified USB parent.' }
            # SetupAPI recorded PNP_VetoOutstandingOpen. Release WASAPI handles
            # while restarting only the verified FIFINE composite USB device.
            try {
                Stop-Service audiosrv -Force
                & pnputil.exe /restart-device $apoUsbParent | Tee-Object -FilePath (Join-Path $apoOutput 'recovery-usb-restart.txt')
                $apoUsbRestartExit=$LASTEXITCODE
                if ($apoUsbRestartExit -eq 3010) { $apoRebootRequired=$true }
                elseif ($apoUsbRestartExit -ne 0) { throw ('FIFINE USB restart failed: '+$apoUsbRestartExit) }
            } finally { Start-Service audiosrv }
            Start-Sleep -Milliseconds 1500
        }
        $apoRepairAfter=(Get-PnpDeviceProperty -InstanceId $apoJournal.MediaDeviceInstanceId -KeyName DEVPKEY_Device_ProblemCode).Data
    } catch { $apoErrors.Add($_.Exception.Message) }
}
& $apoProbe inventory --out (Join-Path $apoOutput 'recovery-inventory.json')
if ($LASTEXITCODE -ne 0) { $apoErrors.Add('Cannot inventory devices after recovery.') }
$apoAfter=Get-Content -LiteralPath (Join-Path $apoOutput 'recovery-inventory.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$apoBefore=Get-Content -LiteralPath (Join-Path $apoOutput 'before-inventory.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$apoCaptureEndpoint=$apoJournal.EndpointId
if (@($apoAfter.captureDevices | Where-Object id -ieq $apoCaptureEndpoint).Count -ne 1) {
    $apoResolved=@(foreach ($apoEndpoint in $apoAfter.captureDevices) {
        if ($apoEndpoint.id -notmatch '^\{0\.0\.1\.00000000\}\.(\{[a-fA-F0-9-]{36}\})$') { continue }
        $apoEndpointKey=Get-Item -LiteralPath ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\'+$Matches[1]+'\Properties')
        $apoEndpointParent=[string]$apoEndpointKey.GetValue('{b3f8fa53-0004-438e-9003-51a46e139bfc},2')
        if ($apoEndpointParent -match '^\{[0-9]+\}\.(.+)$' -and $Matches[1] -ieq $apoJournal.MediaDeviceInstanceId) { $apoEndpoint.id }
    })
    if ($apoResolved.Count -ne 1) { $apoErrors.Add('Cannot uniquely resolve the original physical microphone after removal.'); $apoCaptureEndpoint=$null }
    else { $apoCaptureEndpoint=[string]$apoResolved[0] }
}
$apoCaptureOk=$false
if ($apoCaptureEndpoint) {
    & $apoProbe capture --endpoint $apoCaptureEndpoint --seconds 3 --out (Join-Path $apoOutput 'recovery-capture.json')
    $apoCaptureOk=$LASTEXITCODE -eq 0
}
$apoBeforeEndpoint=@($apoBefore.captureDevices | Where-Object id -ieq $apoJournal.EndpointId)[0]
$apoRemainingComponents=@(Get-PnpDevice -Class AudioProcessingObject -PresentOnly -ErrorAction SilentlyContinue | Where-Object FriendlyName -eq 'ScreenBridge microphone pass-through probe')
$apoResult=[ordered]@{StagedPackagesRemoved=$apoPackagesRemain.Count -eq 0;CertificateTrustRestored=$apoTrustRestored;
    PresentComponentsRemaining=@($apoRemainingComponents | Select-Object -ExpandProperty InstanceId);
    DefaultsUnchanged=($apoAfter.defaults | ConvertTo-Json -Compress) -ceq ($apoBefore.defaults | ConvertTo-Json -Compress);
    EndpointIdentityUnchanged=@($apoAfter.captureDevices | Where-Object { $_.id -ieq $apoJournal.EndpointId -and $_.name -ceq $apoBeforeEndpoint.name }).Count -eq 1;
    OriginalDriverUnchanged=(Get-PnpDeviceProperty -InstanceId $apoJournal.MediaDeviceInstanceId -KeyName DEVPKEY_Device_DriverInfPath).Data -ieq 'wdma_usb.inf';
    CaptureAfterRemovalVerified=$apoCaptureOk;CapturedEndpointId=$apoCaptureEndpoint;RemovalRequiresRestart=$apoRebootRequired;
    DeviceProblemBeforeRepair=$apoRepairBefore;DeviceProblemAfterRecovery=$apoRepairAfter;UsbRestartExitCode=$apoUsbRestartExit;
    AudioServiceRunning=(Get-Service audiosrv).Status -eq 'Running';Errors=@($apoErrors.ToArray())}
[IO.File]::WriteAllText((Join-Path $apoOutput 'recovery-result.json'),($apoResult | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
$apoJournal.Restored=$apoResult.StagedPackagesRemoved -and $apoTrustRestored -and $apoRemainingComponents.Count -eq 0 -and $apoErrors.Count -eq 0
[IO.File]::WriteAllText($JournalPath,($apoJournal | ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
$apoResult | ConvertTo-Json -Depth 5
if (-not $apoJournal.Restored -or -not $apoResult.DefaultsUnchanged -or -not $apoResult.EndpointIdentityUnchanged -or
    -not $apoResult.OriginalDriverUnchanged -or -not $apoCaptureOk) { throw 'Component recovery is incomplete; preserve the journal.' }
