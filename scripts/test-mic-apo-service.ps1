# End-to-end service trial: real microphone, decoded clip, no speaker playback,
# owned-property repair, and exact rollback. No driver or device installation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EndpointId,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$StageDirectory='artifacts/mic-apo-takeover-agent-stage-20261021',
    [switch]$AcousticDiagnostics
)
$ErrorActionPreference='Stop'
$audioRoot=Split-Path -Parent $PSScriptRoot
$audioOut=[IO.Path]::GetFullPath((Join-Path $audioRoot $OutputDirectory))
$audioStage=[IO.Path]::GetFullPath((Join-Path $audioRoot $StageDirectory))
$audioArtifactPrefix=[IO.Path]::GetFullPath((Join-Path $audioRoot 'artifacts'))+[IO.Path]::DirectorySeparatorChar
if (-not $audioOut.StartsWith($audioArtifactPrefix,[StringComparison]::OrdinalIgnoreCase) -or -not $audioStage.StartsWith($audioArtifactPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw 'Trial paths must remain in artifacts.' }
if (Test-Path -LiteralPath $audioOut) { throw 'Use a fresh evidence directory.' }
if (Get-Service ScreenBridgeAudio -ErrorAction SilentlyContinue) { throw 'Do not run a temporary trial over an installed audio service.' }
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run this bounded trial elevated.' }
$agent=Join-Path $audioStage 'ScreenBridge.AudioAgent.exe'
$probe=Join-Path $audioRoot 'windows/tests/ScreenBridge.MicApoProbe/bin/x64/Release/ScreenBridge.MicApoProbe.exe'
$player=Join-Path $audioRoot 'windows/tests/ScreenBridge.AudioCheck/bin/Release/net10.0-windows/ScreenBridge.AudioCheck.exe'
foreach($file in @($agent,$probe,$player,(Join-Path $audioStage 'ScreenBridge.MicApo.dll'))) { if(-not (Test-Path -LiteralPath $file)){throw ('Missing trial binary: '+$file)} }
if (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Classes\CLSID\{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}') { throw 'An existing registration must be investigated before the trial.' }
New-Item -ItemType Directory -Path $audioOut | Out-Null
function Save-AudioJson([string]$Name,$Value) { [IO.File]::WriteAllText((Join-Path $audioOut $Name),($Value|ConvertTo-Json -Depth 12),[Text.UTF8Encoding]::new($false)) }
function Read-AudioInventory { $value=& $probe inventory; if($LASTEXITCODE -ne 0){throw 'Inventory failed.'}; return $value|ConvertFrom-Json }
function Read-AudioStatus { $value=& $agent --status 2> (Join-Path $audioOut 'status-stderr.txt'); if($LASTEXITCODE -ne 0){throw 'Audio agent is not ready.'}; return $value|ConvertFrom-Json }
function Open-AudioFx([bool]$Writable) {
    $rights=[Security.AccessControl.RegistryRights]::QueryValues -bor [Security.AccessControl.RegistryRights]::ReadPermissions
    if($Writable){$rights=$rights -bor [Security.AccessControl.RegistryRights]::SetValue}
    $mode=if($Writable){[Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree}else{[Microsoft.Win32.RegistryKeyPermissionCheck]::ReadSubTree}
    return [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\'+$EndpointId.Substring(17)+'\FxProperties',$mode,$rights)
}
function Read-AudioFx {
    $key=Open-AudioFx $false
    try { return @($key.GetValueNames()|Sort-Object|ForEach-Object{[pscustomobject]@{Name=$_;Kind=$key.GetValueKind($_).ToString();Data=$key.GetValue($_)}}) }
    finally {$key.Dispose()}
}
$before=Read-AudioInventory
$selected=@($before.captureDevices|Where-Object id -eq $EndpointId)
if($selected.Count -ne 1 -or $selected[0].name -notmatch 'fifine'){throw 'Provide the active original FIFINE capture endpoint.'}
$beforeFx=Read-AudioFx
Save-AudioJson 'before-inventory.json' $before
Save-AudioJson 'before-fx.json' $beforeFx
$result=[ordered]@{InjectionVerified=$false;RepairVerified=$false;RegistryRestored=$false;DefaultsUnchanged=$false;EndpointIdentityUnchanged=$false;CaptureAfterRemovalVerified=$false;Error=$null;CleanupErrors=@();AudioSaved=$false}
$cleanup=[Collections.Generic.List[string]]::new()
$process=$null;$capture=$null;$ready=$null;$start=$null
$originalInputLevel=$null
function Invoke-AcousticCapture([string]$Name,[string]$Mode='capture') {
    $captureFile=Join-Path $audioOut ($Name+'.json')
    $acoustic=Start-Process -FilePath $probe -ArgumentList @($Mode,'--endpoint',$EndpointId,'--seconds','6','--out',('"'+$captureFile+'"')) -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $audioOut ($Name+'-stderr.txt'))
    $null=$acoustic.Handle
    Start-Sleep -Milliseconds 700
    & $player --speaker-check (Join-Path $audioOut ($Name+'-speaker.json')) *> (Join-Path $audioOut ($Name+'-speaker.txt'))
    if(-not $acoustic.WaitForExit(10000)){throw 'Acoustic capture exceeded its bound.'}
    $acoustic.WaitForExit()
    if($acoustic.ExitCode -ne 0){throw ('Acoustic capture failed: '+$Name)}
}
$stopName='Local\ScreenBridge.AudioTrial.Stop.'+[guid]::NewGuid().ToString('N')
$stop=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$stopName)
try {
    if($AcousticDiagnostics){
        $deviceState=(& $player --devices)|ConvertFrom-Json
        $originalInputLevel=($deviceState.RecordingState|Where-Object Id -eq $EndpointId).Volume
        Save-AudioJson 'baseline-level.json' @{OriginalVolume=$originalInputLevel}
        & $player --microphone-level $EndpointId '0.5' *> (Join-Path $audioOut 'set-input-level.txt')
        if($LASTEXITCODE -ne 0){throw 'Microphone test volume could not be set.'}
        Invoke-AcousticCapture 'before-acoustic'
    }
    $process=Start-Process -FilePath $agent -ArgumentList @('--trial','75',$stopName) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $audioOut 'agent-stdout.txt') -RedirectStandardError (Join-Path $audioOut 'agent-stderr.txt')
    $null=$process.Handle
    $deadline=(Get-Date).AddSeconds(15)
    do { try{$status=Read-AudioStatus;break}catch{if($process.HasExited){throw 'The temporary audio agent exited.'};Start-Sleep -Milliseconds 250} } while((Get-Date) -lt $deadline)
    if(-not $status.Attached){throw ('Original microphone attachment failed: '+$status.Error)}
    Save-AudioJson 'attached-status.json' $status
    $eventId=[guid]::NewGuid().ToString('N')
    $readyName='Local\ScreenBridgeMicApoReady.'+$eventId
    $startName='Local\ScreenBridgeMicApoStart.'+$eventId
    $ready=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$readyName)
    $start=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$startName)
    $capture=Start-Process -FilePath $probe -ArgumentList @('probe-load','--endpoint',$EndpointId,'--seconds','6','--ready-event',$readyName,'--start-event',$startName,'--out',('"'+(Join-Path $audioOut 'engine-load.json')+'"')) -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $audioOut 'probe-stderr.txt') -RedirectStandardOutput (Join-Path $audioOut 'probe-stdout.txt')
    $null=$capture.Handle
    if(-not $ready.WaitOne(5000)){throw 'Probe mapping handshake failed.'}
    Restart-Service audiosrv -Force
    Start-Sleep -Milliseconds 800
    $start.Set()|Out-Null
    Start-Sleep -Milliseconds 800
    if($AcousticDiagnostics){
        $speaker=Start-Process -FilePath $player -ArgumentList @('--speaker-check',('"'+(Join-Path $audioOut 'during-speaker.json')+'"')) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $audioOut 'during-speaker.txt') -RedirectStandardError (Join-Path $audioOut 'during-speaker-stderr.txt')
    }
    & $player --live-tone (Join-Path $audioOut 'playback') $EndpointId --trial-pid $process.Id *> (Join-Path $audioOut 'playback.txt')
    if($LASTEXITCODE -ne 0){throw 'App-to-service tone playback failed.'}
    if(-not $capture.WaitForExit(12000)){throw 'Capture exceeded its bound.'}
    $capture.WaitForExit()
    $load=Get-Content -LiteralPath (Join-Path $audioOut 'engine-load.json') -Raw -Encoding UTF8|ConvertFrom-Json
    $result.InjectionVerified=[bool]($capture.ExitCode -eq 0 -and $load.loadedOutsideProbeProcess -and $load.apoProcessCalls -gt 0 -and $load.peak -gt 0.15 -and $load.tone440Amplitude -gt 0.02)
    if(-not $result.InjectionVerified){throw 'The actual FIFINE stream did not verify the injected 440 Hz tone.'}
    Save-AudioJson 'during-inventory.json' (Read-AudioInventory)
    if($AcousticDiagnostics){
        Save-AudioJson 'during-levels.json' ((& $player --devices)|ConvertFrom-Json)
        Invoke-AcousticCapture 'during-raw-acoustic' 'capture-raw'
    }
    # Simulate an OS/driver refresh of only the owned settings. Preserve every
    # foreign property; no device node, driver, endpoint ID or default is changed.
    $key=Open-AudioFx $true
    try {
        foreach($name in @('{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},7','{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},15','{d3993a3f-99c2-4402-b5ec-a92a0367664b},7')) {
            $original=@($beforeFx|Where-Object Name -eq $name)
            if($original.Count -eq 0){$key.DeleteValue($name,$false)}
            else{$key.SetValue($name,$original[0].Data,[Enum]::Parse([Microsoft.Win32.RegistryValueKind],$original[0].Kind))}
        }
    } finally {$key.Dispose()}
    Save-AudioJson 'simulated-reset-fx.json' (Read-AudioFx)
    $repairDeadline=(Get-Date).AddSeconds(9)
    do {
        Start-Sleep -Milliseconds 400
        $repaired=Read-AudioStatus
        $fx=Read-AudioFx
        if($repaired.Repairs -gt $status.Repairs -and @($fx|Where-Object{ $_.Name -eq '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},15' -and $_.Data -contains '{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}' }).Count -eq 1){$result.RepairVerified=$true;break}
    } while((Get-Date) -lt $repairDeadline)
    Save-AudioJson 'repaired-status.json' $repaired
    if(-not $result.RepairVerified){throw 'Owned FX membership was not automatically repaired.'}
} catch { $result.Error=$_.Exception.Message }
finally {
    $stop.Set()|Out-Null
    if($capture -and -not $capture.HasExited){if($start){$start.Set()|Out-Null};$capture.WaitForExit(16000)|Out-Null}
    if($process){
        if(-not $process.WaitForExit(15000)){$cleanup.Add('Agent required forced termination.');Stop-Process -Id $process.Id -Force}
        $process.WaitForExit()
        if($process.ExitCode -ne 0){$cleanup.Add('Temporary agent exit was nonzero: '+$process.ExitCode)}
    }
    try {
        & $agent --detach *> (Join-Path $audioOut 'detach.txt')
        if($LASTEXITCODE -ne 0){throw 'Audio rollback failed.'}
        Restart-Service audiosrv -Force
        Start-Sleep -Milliseconds 800
        $after=Read-AudioInventory
        Save-AudioJson 'after-inventory.json' $after
        $afterFx=Read-AudioFx
        Save-AudioJson 'after-fx.json' $afterFx
        $result.RegistryRestored=($beforeFx|ConvertTo-Json -Depth 8 -Compress) -ceq ($afterFx|ConvertTo-Json -Depth 8 -Compress)
        $result.DefaultsUnchanged=($before.defaults|ConvertTo-Json -Compress) -ceq ($after.defaults|ConvertTo-Json -Compress)
        $result.EndpointIdentityUnchanged=@($after.captureDevices|Where-Object id -eq $EndpointId).Count -eq 1
        & $probe capture --endpoint $EndpointId --seconds 2 --out (Join-Path $audioOut 'after-capture.json')|Out-Null
        $result.CaptureAfterRemovalVerified=$LASTEXITCODE -eq 0
    } catch {$cleanup.Add($_.Exception.Message)}
    if($ready){$ready.Dispose()};if($start){$start.Dispose()};$stop.Dispose()
    if($null -ne $originalInputLevel){
        & $player --microphone-level $EndpointId ([float]$originalInputLevel).ToString([Globalization.CultureInfo]::InvariantCulture) *> (Join-Path $audioOut 'restore-input-level.txt')
        if($LASTEXITCODE -ne 0){$cleanup.Add('Microphone test volume restoration failed.')}
    }
    $result.CleanupErrors=@($cleanup.ToArray())
    Save-AudioJson 'result.json' $result
}
$result|ConvertTo-Json -Depth 6
if($result.Error -or $cleanup.Count -gt 0 -or -not $result.RegistryRestored -or -not $result.DefaultsUnchanged -or -not $result.EndpointIdentityUnchanged -or -not $result.CaptureAfterRemovalVerified){throw 'Service trial failed; inspect its evidence directory.'}
