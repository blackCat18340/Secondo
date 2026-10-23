[CmdletBinding()]
param([Parameter(Mandatory)][string]$JournalPath)
$ErrorActionPreference='Stop'
$apoIdentity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($apoIdentity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Resuming the APO trial needs elevation.' }
$apoJournal=Get-Content -LiteralPath $JournalPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($apoJournal.Schema -ne 1 -or -not $apoJournal.DeferredReconnect -or $apoJournal.Restored -or
    $apoJournal.CertificateThumbprint -ne 'D6DA26FE81CA8D30F9AEE9B45957B79FE22FF324') { throw 'This is not an active staged reconnect trial.' }
$apoOutput=Split-Path -Parent ([IO.Path]::GetFullPath($JournalPath))
$apoPackage=$apoJournal.PackageDirectory
$apoManifestPath=Join-Path $apoPackage 'package.json'
if ((Get-FileHash -LiteralPath $apoManifestPath -Algorithm SHA256).Hash -ne $apoJournal.PackageManifestSha256) { throw 'Staged package manifest changed.' }
$apoManifest=Get-Content -LiteralPath $apoManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
foreach ($apoFile in $apoManifest.Files) {
    if ([IO.Path]::GetFileName($apoFile.Name) -cne $apoFile.Name -or
        (Get-FileHash -LiteralPath (Join-Path $apoPackage $apoFile.Name) -Algorithm SHA256).Hash -ne $apoFile.Sha256) { throw 'Staged package files changed.' }
}
$apoProbe=Join-Path (Split-Path -Parent $PSScriptRoot) 'windows/tests/ScreenBridge.MicApoProbe/bin/x64/Release/ScreenBridge.MicApoProbe.exe'
if ((Get-FileHash -LiteralPath $apoProbe -Algorithm SHA256).Hash -ne $apoJournal.ProbeSha256) { throw 'The diagnostic probe changed after staging.' }
$apoArrival=(Get-PnpDeviceProperty -InstanceId $apoJournal.MediaDeviceInstanceId -KeyName DEVPKEY_Device_LastArrivalDate).Data
if (-not $apoArrival -or $apoArrival.ToUniversalTime() -le [DateTime]::Parse($apoJournal.RequiredReconnectAfterUtc).ToUniversalTime()) {
    throw 'No FIFINE reconnect after staging has been detected. The staged package is still waiting; do not reinstall or restage it.'
}
$apoResult=[ordered]@{Status='Testing';RealMicrophoneApoLoadVerified=$false;EndpointIdentityPreservedDuringInstall=$null;
    TrialEndpointId=$null;ReconnectUtc=$apoArrival.ToUniversalTime().ToString('o');Recovery=$null;Error=$null;CleanupError=$null}
Start-Transcript -LiteralPath (Join-Path $apoOutput 'resume-transcript.txt') -Append | Out-Null
try {
    # Bind the installed INF bytes to the journal before touching the endpoint.
    $apoDrivers=@(Get-WindowsDriver -Online | Where-Object Driver -iin $apoJournal.PublishedDrivers)
    if ($apoDrivers.Count -ne 2) { throw 'Both staged packages must still be installed.' }
    foreach ($apoDriver in $apoDrivers) {
        $apoExpected=@($apoManifest.Files | Where-Object Name -ieq ([IO.Path]::GetFileName($apoDriver.OriginalFileName)))
        if ($apoExpected.Count -ne 1 -or (Get-FileHash -LiteralPath $apoDriver.OriginalFileName -Algorithm SHA256).Hash -ne $apoExpected[0].Sha256) { throw 'Installed driver differs from the staged package.' }
    }
    & $apoProbe inventory --out (Join-Path $apoOutput 'resume-inventory.json')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inventory the reconnected microphone.' }
    $apoInventory=Get-Content -LiteralPath (Join-Path $apoOutput 'resume-inventory.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $apoEndpoints=@(foreach ($apoEndpoint in $apoInventory.captureDevices) {
        if ($apoEndpoint.id -notmatch '^\{0\.0\.1\.00000000\}\.(\{[a-fA-F0-9-]{36}\})$') { continue }
        $apoKey=Get-Item -LiteralPath ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\'+$Matches[1]+'\Properties')
        $apoParent=[string]$apoKey.GetValue('{b3f8fa53-0004-438e-9003-51a46e139bfc},2')
        if ($apoParent -match '^\{[0-9]+\}\.(.+)$' -and $Matches[1] -ieq $apoJournal.MediaDeviceInstanceId) { $apoEndpoint.id }
    })
    if ($apoEndpoints.Count -ne 1) { throw 'The active recording endpoint cannot be uniquely matched to the original FIFINE.' }
    $apoResult.TrialEndpointId=[string]$apoEndpoints[0]
    $apoResult.EndpointIdentityPreservedDuringInstall=$apoResult.TrialEndpointId -ieq $apoJournal.EndpointId
    $apoSnapshot=Join-Path $apoOutput 'endpoint/fifine-snapshot.json'
    & (Join-Path $PSScriptRoot 'test-mic-apo-device.ps1') -Action Prepare -UseDeviceComponent -EndpointId $apoResult.TrialEndpointId -SnapshotPath $apoSnapshot
    & (Join-Path $PSScriptRoot 'test-mic-apo-device.ps1') -Action Trial -ReloadAudioService -SnapshotPath $apoSnapshot
    $apoTrial=Get-Content -LiteralPath (Join-Path $apoOutput 'endpoint/trial-result.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $apoResult.RealMicrophoneApoLoadVerified=[bool]$apoTrial.RealMicrophoneApoLoadVerified
    $apoResult.Status='TrialCompleted'
} catch { $apoResult.Error=$_.Exception.Message; $apoResult.Status='TrialFailed' }
finally {
    try { & (Join-Path $PSScriptRoot 'restore-mic-apo-component.ps1') -JournalPath $JournalPath }
    catch { $apoResult.CleanupError=$_.Exception.Message }
    $apoRecoveryPath=Join-Path $apoOutput 'recovery-result.json'
    if (Test-Path -LiteralPath $apoRecoveryPath) { $apoResult.Recovery=Get-Content -LiteralPath $apoRecoveryPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    [IO.File]::WriteAllText((Join-Path $apoOutput 'resume-result.json'),($apoResult | ConvertTo-Json -Depth 7),[Text.UTF8Encoding]::new($false))
    Stop-Transcript | Out-Null
}
$apoResult | ConvertTo-Json -Depth 7
if ($apoResult.Error -or $apoResult.CleanupError) { throw 'The resumed trial did not pass; inspect resume-result.json.' }
