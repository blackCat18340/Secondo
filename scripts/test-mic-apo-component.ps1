[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EndpointId,
    [Parameter(Mandatory)][string]$MediaDeviceInstanceId,
    [switch]$RestartUsbParent,
    [switch]$WaitForUsbReconnect,
    [switch]$StageForUsbReconnect,
    [switch]$UseSoftwareChild,
    [ValidateRange(15,300)][int]$ReconnectTimeoutSeconds=180,
    [string]$PackageDirectory = 'artifacts/mic-apo-component-package-20261021',
    [string]$OutputDirectory = 'artifacts/mic-apo-component-trial-20261021'
)
$ErrorActionPreference = 'Stop'
if (-not $UseSoftwareChild) { throw 'The USB extension path caused Code 10 on FIFINE and is disabled. Use -UseSoftwareChild for the bounded software-component trial.' }
if ($UseSoftwareChild -and ($RestartUsbParent -or $WaitForUsbReconnect -or $StageForUsbReconnect)) { throw 'The software-child trial does not reconfigure or reconnect the physical USB device.' }
if ($RestartUsbParent -and $WaitForUsbReconnect) { throw 'Choose either a software restart or a manual USB reconnect.' }
if ($StageForUsbReconnect -and ($RestartUsbParent -or $WaitForUsbReconnect)) { throw 'Staging for a later reconnect is a separate action.' }
$apoRoot = Split-Path -Parent $PSScriptRoot
$apoPackage = [IO.Path]::GetFullPath((Join-Path $apoRoot $PackageDirectory))
$apoOutput = [IO.Path]::GetFullPath((Join-Path $apoRoot $OutputDirectory))
$apoIdentity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($apoIdentity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this temporary component trial from an elevated PowerShell.'
}
if (Test-Path -LiteralPath $apoOutput) { throw 'Use a new output directory; preserve earlier recovery evidence.' }
New-Item -ItemType Directory -Path $apoOutput | Out-Null
Start-Transcript -LiteralPath (Join-Path $apoOutput 'component-transcript.txt') | Out-Null
$apoManifest = Get-Content -LiteralPath (Join-Path $apoPackage 'package.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($apoManifest.Schema -ne 1 -or $apoManifest.ClassId -ne '{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}' -or
    $apoManifest.HardwareId -ne 'USB\VID_3142&PID_0688&MI_00') { throw 'Unexpected component package.' }
foreach ($apoFile in $apoManifest.Files) {
    if ([IO.Path]::GetFileName($apoFile.Name) -cne $apoFile.Name -or
        (Get-FileHash -LiteralPath (Join-Path $apoPackage $apoFile.Name) -Algorithm SHA256).Hash -ne $apoFile.Sha256) {
        throw 'The component package changed after signing.'
    }
}
$apoParent = Get-PnpDevice -InstanceId $MediaDeviceInstanceId
$apoHardware = (Get-PnpDeviceProperty -InstanceId $MediaDeviceInstanceId -KeyName DEVPKEY_Device_HardwareIds).Data
$apoDriver = (Get-PnpDeviceProperty -InstanceId $MediaDeviceInstanceId -KeyName DEVPKEY_Device_DriverInfPath).Data
$apoEndpointParent = (Get-PnpDeviceProperty -InstanceId ('SWD\MMDEVAPI\' + $EndpointId) -KeyName DEVPKEY_Device_Parent).Data
if ($apoParent.Status -ne 'OK' -or $apoHardware -notcontains $apoManifest.HardwareId -or
    $apoDriver -ine 'wdma_usb.inf' -or $apoEndpointParent -ine $MediaDeviceInstanceId) {
    throw 'The capture endpoint does not belong to the expected active FIFINE USB audio interface.'
}
$apoInfNames = @('ScreenBridge.MicApo.inf','ScreenBridge.MicApo.Extension.inf')
function Find-TrialPackages {
    @(Get-WindowsDriver -Online | Where-Object { [IO.Path]::GetFileName($_.OriginalFileName) -iin $apoInfNames })
}
if (@(Find-TrialPackages).Count) { throw 'A component package from an earlier trial is still staged. Recover it first.' }
$apoCertificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Join-Path $apoPackage 'ScreenBridge.MicApo.Test.cer'))
if ($apoCertificate.Thumbprint -ne $apoManifest.CertificateThumbprint -or $apoCertificate.Subject -ne 'CN=ScreenBridge MicApo Test') {
    throw 'Unexpected development certificate.'
}
$apoProbe = Join-Path $apoRoot 'windows/tests/ScreenBridge.MicApoProbe/bin/x64/Release/ScreenBridge.MicApoProbe.exe'
$apoBaselinePath = Join-Path $apoOutput 'before-inventory.json'
& $apoProbe inventory --out $apoBaselinePath
if ($LASTEXITCODE -ne 0) { throw 'Cannot inventory recording devices.' }
$apoBefore = Get-Content -LiteralPath $apoBaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
$apoBeforeTarget=@($apoBefore.captureDevices | Where-Object id -ieq $EndpointId)
if ($apoBeforeTarget.Count -ne 1) { throw 'The selected microphone is not uniquely active.' }
$apoBeforeTarget=$apoBeforeTarget[0]
$apoTrialEndpointId=$EndpointId
function Resolve-CurrentFifineEndpoint([string]$ReportName) {
    $apoInventoryPath=Join-Path $apoOutput $ReportName
    & $apoProbe inventory --out $apoInventoryPath
    if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve the microphone after reconnect.' }
    $apoCurrentInventory=Get-Content -LiteralPath $apoInventoryPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $apoMatches=@(foreach ($apoCandidate in $apoCurrentInventory.captureDevices) {
        if ($apoCandidate.name -cne $apoBeforeTarget.name -or $apoCandidate.id -notmatch '^\{0\.0\.1\.00000000\}\.(\{[0-9a-fA-F-]{36}\})$') { continue }
        $apoCandidateGuid=$Matches[1]
        $apoCandidateKey=Get-Item -LiteralPath ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\'+$apoCandidateGuid+'\Properties')
        $apoCandidateParent=[string]$apoCandidateKey.GetValue('{b3f8fa53-0004-438e-9003-51a46e139bfc},2')
        if ($apoCandidateParent -match '^\{[0-9]+\}\.(.+)$' -and $Matches[1] -ieq $MediaDeviceInstanceId) { $apoCandidate.id }
    })
    if ($apoMatches.Count -ne 1) { throw 'Cannot uniquely match the reconnected endpoint to the original FIFINE USB audio interface.' }
    return [string]$apoMatches[0]
}
& $apoProbe capture --endpoint $EndpointId --seconds 3 --out (Join-Path $apoOutput 'before-capture.json')
if ($LASTEXITCODE -ne 0) { throw 'The original microphone baseline capture failed.' }
$apoJournal = [ordered]@{Schema=1;PackageDirectory=$apoPackage;EndpointId=$EndpointId;MediaDeviceInstanceId=$MediaDeviceInstanceId;
    CertificateThumbprint=$apoCertificate.Thumbprint;CertificateStoresAdded=@();DriverStagingStarted=$false;PublishedDrivers=@();Restored=$false;
    PackageManifestSha256=(Get-FileHash -LiteralPath (Join-Path $apoPackage 'package.json') -Algorithm SHA256).Hash;
    ProbeSha256=(Get-FileHash -LiteralPath $apoProbe -Algorithm SHA256).Hash;DeferredReconnect=$false;RequiredReconnectAfterUtc=$null}
function Save-ComponentJournal {
    [IO.File]::WriteAllText((Join-Path $apoOutput 'component-journal.json'), ($apoJournal | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
}
$script:apoRestartRequested=$false
function Invoke-TrialPnp([string[]]$Arguments, [string]$LogName) {
    & pnputil.exe @Arguments | Tee-Object -FilePath (Join-Path $apoOutput $LogName)
    $apoPnpExit = $LASTEXITCODE
    if ($apoPnpExit -eq 3010) {
        $script:apoRestartRequested=$true
        # ERROR_SUCCESS_REBOOT_REQUIRED is success, not an installation or
        # deletion failure. Keep cleaning all owned packages in finally.
    } elseif ($apoPnpExit -ne 0) { throw ('PnP operation needs attention; exit ' + $apoPnpExit + ': ' + ($Arguments -join ' ')) }
}
$apoFailure = $null
$apoDeferCleanup=$false
$apoComponentHost=$null
$apoComponentReadyEvent=$null
$apoComponentStopEvent=$null
$apoCleanupErrors = [Collections.Generic.List[string]]::new()
$apoResult = [ordered]@{RealMicrophoneApoLoadVerified=$false;PackagesRemoved=$false;CertificateTrustRestored=$false;
    DefaultsUnchanged=$false;EndpointIdentityUnchanged=$false;OriginalDriverUnchanged=$false;CaptureAfterRemovalVerified=$false;
    Error=$null;CleanupErrors=@();BootSettingsChanged=$false;DeviceRestartRequested=$false;UsbParentRestarted=$false;
    OriginalEndpointId=$EndpointId;TrialEndpointId=$EndpointId;EndpointIdentityPreservedDuringInstall=$null;Status='Testing';
    AttachmentMethod=$(if($UseSoftwareChild){'SwDeviceCreate'}else{'USB extension'})}
Save-ComponentJournal
try {
    foreach ($apoStoreName in @('Root','TrustedPublisher')) {
        $apoStore = [Security.Cryptography.X509Certificates.X509Store]::new($apoStoreName,'LocalMachine')
        $apoStore.Open('ReadWrite')
        try {
            if (-not @($apoStore.Certificates | Where-Object Thumbprint -eq $apoCertificate.Thumbprint).Count) {
                # Write recovery intent before modifying the machine store.
                $apoJournal.CertificateStoresAdded += $apoStoreName; Save-ComponentJournal
                $apoStore.Add($apoCertificate)
            }
        } finally { $apoStore.Close() }
    }
    foreach ($apoCat in @('ScreenBridge.MicApo.cat','ScreenBridge.MicApo.Extension.cat','ScreenBridge.MicApo.dll')) {
        $apoSignature = Get-AuthenticodeSignature -LiteralPath (Join-Path $apoPackage $apoCat)
        if ($apoSignature.Status -ne 'Valid' -or $apoSignature.SignerCertificate.Thumbprint -ne $apoCertificate.Thumbprint) {
            throw ('Development signature verification failed: ' + $apoCat)
        }
    }
    # Only user-mode APO DLLs and a null-driver child. No bcdedit, Secure Boot,
    # protected-audio or code-integrity policy changes in this trial.
    $apoJournal.DriverStagingStarted=$true; Save-ComponentJournal
    Invoke-TrialPnp @('/add-driver',(Join-Path $apoPackage $apoInfNames[0]),'/install') 'component-install.txt'
    $apoJournal.PublishedDrivers=@(Find-TrialPackages | Select-Object -ExpandProperty Driver); Save-ComponentJournal
    if ($UseSoftwareChild) {
        $apoEventId=[guid]::NewGuid().ToString('N')
        $apoReadyName='Local\ScreenBridgeMicComponentReady.'+$apoEventId
        $apoStopName='Local\ScreenBridgeMicComponentStop.'+$apoEventId
        $apoComponentReadyEvent=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$apoReadyName)
        $apoComponentStopEvent=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$apoStopName)
        $apoHostArgs=@('component-host','--parent',$MediaDeviceInstanceId,'--lease-seconds','180','--out',('"'+(Join-Path $apoOutput 'software-child.json')+'"'),
            '--ready-event',$apoReadyName,'--stop-event',$apoStopName)
        $apoHostStart=@{FilePath=$apoProbe;ArgumentList=$apoHostArgs;WindowStyle='Hidden';PassThru=$true;
            RedirectStandardOutput=(Join-Path $apoOutput 'component-host-stdout.txt');RedirectStandardError=(Join-Path $apoOutput 'component-host-stderr.txt')}
        $apoComponentHost=Start-Process @apoHostStart
        $null=$apoComponentHost.Handle
        if(-not $apoComponentReadyEvent.WaitOne(35000)){throw 'Software child did not signal readiness; inspect component-host-stderr.txt.'}
        $apoSoftwareChild=Get-Content -LiteralPath (Join-Path $apoOutput 'software-child.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        # A null-driver APO has no function driver to start. Require a healthy
        # enumerated node, then validate its actual HKR COM registration below.
        if(-not $apoSoftwareChild.deviceEnumerated -or $apoSoftwareChild.problemCode -ne 0){throw ('Software child enumeration failed: '+$apoSoftwareChild.problemCode)}
    } else {
        Invoke-TrialPnp @('/add-driver',(Join-Path $apoPackage $apoInfNames[1]),'/install') 'extension-install.txt'
        $apoJournal.PublishedDrivers=@(Find-TrialPackages | Select-Object -ExpandProperty Driver); Save-ComponentJournal
    }
    if ($StageForUsbReconnect) {
        $apoJournal.RequiredReconnectAfterUtc=[DateTime]::UtcNow.ToString('o')
        $apoJournal.DeferredReconnect=$true
        Save-ComponentJournal
        $apoResult.Status='AwaitingManualUsbReconnect'
        foreach ($apoPendingCheck in @('DefaultsUnchanged','EndpointIdentityUnchanged','OriginalDriverUnchanged','CaptureAfterRemovalVerified')) { $apoResult[$apoPendingCheck]=$null }
        $apoDeferCleanup=$true
        Write-Output 'APO packages are staged for a later reconnect. Resume with resume-mic-apo-component.ps1, or recover with restore-mic-apo-component.ps1 using this journal.'
        return
    }
    if ($RestartUsbParent) {
        $apoUsbParent=(Get-PnpDeviceProperty -InstanceId $MediaDeviceInstanceId -KeyName DEVPKEY_Device_Parent).Data
        if ($apoUsbParent -notmatch '^USB\\VID_3142&PID_0688\\[^\\]+$') { throw 'The USB parent does not match this FIFINE device.' }
        $apoUsbDevice=Get-PnpDevice -InstanceId $apoUsbParent
        if ($apoUsbDevice.Class -ine 'USB' -or $apoUsbDevice.Status -ne 'OK') { throw 'The verified FIFINE USB parent is not active.' }
        & pnputil.exe /restart-device $apoUsbParent | Tee-Object -FilePath (Join-Path $apoOutput 'usb-parent-restart.txt')
        $apoUsbRestartExit=$LASTEXITCODE
        if ($apoUsbRestartExit -ne 0) { throw ('FIFINE USB parent restart needs a physical reconnect or reboot; exit ' + $apoUsbRestartExit) }
        $apoResult.UsbParentRestarted=$true
    }
    $apoComponent = $null
    $apoComponentDeadline=[DateTime]::UtcNow.AddSeconds(10)
    if ($WaitForUsbReconnect) {
        $apoComponentDeadline=[DateTime]::UtcNow.AddSeconds($ReconnectTimeoutSeconds)
        [IO.File]::WriteAllText((Join-Path $apoOutput 'reconnect-request.json'),(@{
            Status='AwaitingFifineReconnect';EndpointId=$EndpointId;MediaDeviceInstanceId=$MediaDeviceInstanceId;
            ExpiresUtc=$apoComponentDeadline.ToString('o');Instruction='Unplug FIFINE USB and reconnect to the same USB port.'
        } | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
        Write-Output 'Ready for the FIFINE USB reconnect. The trial will clean up automatically on timeout.'
    }
    do {
        if($UseSoftwareChild){
            $apoComponent=Get-PnpDevice -InstanceId $apoSoftwareChild.instanceId
            if($apoComponent.Class -ine 'AudioProcessingObject'){throw 'Software child is not an APO component.'}
        }else{
            $apoComponent = Get-PnpDevice -Class AudioProcessingObject -ErrorAction SilentlyContinue |
                Where-Object { $_.FriendlyName -eq 'ScreenBridge microphone pass-through probe' -and $_.Status -eq 'OK' } | Select-Object -First 1
        }
        if ($apoComponent) { break }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $apoComponentDeadline)
    if (-not $apoComponent) { throw 'The APO child did not become active. Inspect SetupAPI; no load pass is recorded.' }
    $apoTrialEndpointId=Resolve-CurrentFifineEndpoint 'after-attach-inventory.json'
    $apoResult.TrialEndpointId=$apoTrialEndpointId
    $apoResult.EndpointIdentityPreservedDuringInstall=$apoTrialEndpointId -ieq $EndpointId
    $apoComponent | Select-Object Status,InstanceId,FriendlyName | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $apoOutput 'component-device.json') -Encoding UTF8
    $apoSnapshot = Join-Path $apoOutput 'endpoint/fifine-snapshot.json'
    & (Join-Path $PSScriptRoot 'test-mic-apo-device.ps1') -Action Prepare -UseDeviceComponent -ComponentInstanceId $apoComponent.InstanceId -EndpointId $apoTrialEndpointId -SnapshotPath $apoSnapshot
    & (Join-Path $PSScriptRoot 'test-mic-apo-device.ps1') -Action Trial -ReloadAudioService -SnapshotPath $apoSnapshot
    $apoTrial = Get-Content -LiteralPath (Join-Path $apoOutput 'endpoint/trial-result.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $apoResult.RealMicrophoneApoLoadVerified=[bool]$apoTrial.RealMicrophoneApoLoadVerified
} catch { $apoFailure=$_.Exception.Message; $apoResult.Error=$apoFailure }
finally {
    if (-not $apoDeferCleanup) {
    $apoEndpointJournal = Join-Path $apoOutput 'endpoint/trial-journal.jsonl'
    if (Test-Path -LiteralPath $apoEndpointJournal) {
        try {
            $apoEndpointState = Get-Content -LiteralPath $apoEndpointJournal -Encoding UTF8 | Select-Object -Last 1 | ConvertFrom-Json
            if (-not $apoEndpointState.Restored) {
                & (Join-Path $PSScriptRoot 'test-mic-apo-device.ps1') -Action Restore -SnapshotPath (Join-Path $apoOutput 'endpoint/fifine-snapshot.json')
            }
        } catch { $apoCleanupErrors.Add($_.Exception.Message) }
    }
    try {
        if($apoComponentStopEvent){$apoComponentStopEvent.Set()|Out-Null}
        if($apoComponentHost -and -not $apoComponentHost.HasExited){
            if(-not $apoComponentHost.WaitForExit(10000)){$apoComponentHost.Kill();$apoComponentHost.WaitForExit();throw 'Software child controller did not close normally.'}
        }
    } catch {$apoCleanupErrors.Add($_.Exception.Message)}
    if($apoComponentReadyEvent){$apoComponentReadyEvent.Dispose()}
    if($apoComponentStopEvent){$apoComponentStopEvent.Dispose()}
    if ($apoJournal.DriverStagingStarted) {
        try {
            # Discover even a partially staged failed installation. Remove the
            # extension first, then its component, and verify exact INF bytes.
            $apoOwned = @(Find-TrialPackages | Sort-Object { if ([IO.Path]::GetFileName($_.OriginalFileName) -ieq $apoInfNames[1]) {0} else {1} })
            $apoJournal.PublishedDrivers=@($apoOwned | Select-Object -ExpandProperty Driver); Save-ComponentJournal
            foreach ($apoOwnedDriver in $apoOwned) {
                $apoExpectedInf=@($apoManifest.Files | Where-Object Name -ieq ([IO.Path]::GetFileName($apoOwnedDriver.OriginalFileName)))[0]
                if ((Get-FileHash -LiteralPath $apoOwnedDriver.OriginalFileName -Algorithm SHA256).Hash -ne $apoExpectedInf.Sha256 -or
                    $apoOwnedDriver.Driver -notmatch '^oem\d+\.inf$') { throw 'Refusing to remove a driver that does not match the trial package.' }
                Invoke-TrialPnp @('/delete-driver',$apoOwnedDriver.Driver,'/uninstall') ('remove-' + $apoOwnedDriver.Driver + '.txt')
            }
            $apoResult.PackagesRemoved=@(Find-TrialPackages).Count -eq 0
        } catch { $apoCleanupErrors.Add($_.Exception.Message) }
    } else { $apoResult.PackagesRemoved=$true }
    # Keep trust until no package from this trial remains installed.
    if ($apoResult.PackagesRemoved) {
        try {
            foreach ($apoStoreName in $apoJournal.CertificateStoresAdded) {
                $apoStore=[Security.Cryptography.X509Certificates.X509Store]::new($apoStoreName,'LocalMachine')
                $apoStore.Open('ReadWrite')
                try { foreach ($apoCert in @($apoStore.Certificates | Where-Object Thumbprint -eq $apoCertificate.Thumbprint)) { $apoStore.Remove($apoCert) } }
                finally { $apoStore.Close() }
                if (Test-Path -LiteralPath ('Cert:\LocalMachine\' + $apoStoreName + '\' + $apoCertificate.Thumbprint)) { throw 'Development certificate remains trusted.' }
            }
            $apoResult.CertificateTrustRestored=$true
        } catch { $apoCleanupErrors.Add($_.Exception.Message) }
    }
    try {
        & $apoProbe inventory --out (Join-Path $apoOutput 'after-inventory.json')
        if ($LASTEXITCODE -ne 0) { throw 'Cannot verify recording device inventory after removal.' }
        $apoAfter=Get-Content -LiteralPath (Join-Path $apoOutput 'after-inventory.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $apoResult.DefaultsUnchanged=($apoAfter.defaults | ConvertTo-Json -Compress) -ceq ($apoBefore.defaults | ConvertTo-Json -Compress)
        $apoBeforeTarget=@($apoBefore.captureDevices | Where-Object id -ieq $EndpointId)[0]
        $apoResult.EndpointIdentityUnchanged=@($apoAfter.captureDevices | Where-Object { $_.id -ieq $EndpointId -and $_.name -ceq $apoBeforeTarget.name }).Count -eq 1
        $apoResult.OriginalDriverUnchanged=(Get-PnpDeviceProperty -InstanceId $MediaDeviceInstanceId -KeyName DEVPKEY_Device_DriverInfPath).Data -ieq $apoDriver
        $apoCaptureAfterId=Resolve-CurrentFifineEndpoint 'after-resolve-inventory.json'
        & $apoProbe capture --endpoint $apoCaptureAfterId --seconds 3 --out (Join-Path $apoOutput 'after-capture.json')
        $apoResult.CaptureAfterRemovalVerified=$LASTEXITCODE -eq 0
    } catch { $apoCleanupErrors.Add($_.Exception.Message) }
    $apoResult.CleanupErrors=@($apoCleanupErrors.ToArray())
    $apoResult.DeviceRestartRequested=$script:apoRestartRequested
    $apoJournal.Restored=$apoResult.PackagesRemoved -and $apoResult.CertificateTrustRestored -and $apoCleanupErrors.Count -eq 0
    $apoResult.Status=if ($apoFailure) { 'TrialFailed' } else { 'TrialCompleted' }
    }
    $apoResult.DeviceRestartRequested=$script:apoRestartRequested
    Save-ComponentJournal
    [IO.File]::WriteAllText((Join-Path $apoOutput 'component-result.json'), ($apoResult | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    Stop-Transcript | Out-Null
}
Get-Content -LiteralPath (Join-Path $apoOutput 'component-result.json') -Encoding UTF8
if (-not $apoJournal.Restored -or -not $apoResult.DefaultsUnchanged -or -not $apoResult.EndpointIdentityUnchanged -or
    -not $apoResult.OriginalDriverUnchanged -or -not $apoResult.CaptureAfterRemovalVerified) { throw 'Post-trial recovery verification failed; preserve the component journal.' }
if ($apoFailure) { throw $apoFailure }
