# Bounded, audible demonstration. Only post-APO microphone capture is played.
[CmdletBinding()]
param(
    [string]$EndpointId='{0.0.1.00000000}.{4966f770-8265-446a-bf64-9095f3604ff6}',
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$StageDirectory='artifacts/mic-apo-takeover-agent-stage-20261021',
    [Nullable[float]]$RestoreMicrophoneVolume=$null,
    [switch]$SkipInitialAudioRestart,
    [switch]$NativeMonitor
)
$ErrorActionPreference='Stop'
$audioRoot=Split-Path -Parent $PSScriptRoot
$audioOut=[IO.Path]::GetFullPath((Join-Path $audioRoot $OutputDirectory))
$audioStage=[IO.Path]::GetFullPath((Join-Path $audioRoot $StageDirectory))
$audioPrefix=[IO.Path]::GetFullPath((Join-Path $audioRoot 'artifacts'))+[IO.Path]::DirectorySeparatorChar
if (-not $audioOut.StartsWith($audioPrefix,[StringComparison]::OrdinalIgnoreCase) -or -not $audioStage.StartsWith($audioPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw 'Demo paths must remain in artifacts.' }
if (Test-Path -LiteralPath $audioOut) { throw 'Use a fresh evidence directory.' }
if (Get-Service ScreenBridgeAudio -ErrorAction SilentlyContinue) { throw 'Do not start a temporary agent over an installed service.' }
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Temporary APO attachment needs administrator rights.' }
if (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Classes\CLSID\{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}') { throw 'Investigate the existing APO registration first.' }
$agent=Join-Path $audioStage 'ScreenBridge.AudioAgent.exe'
$probe=Join-Path $audioRoot 'windows/tests/ScreenBridge.MicApoProbe/bin/x64/Release/ScreenBridge.MicApoProbe.exe'
$listener=Join-Path $audioRoot 'windows/tests/ScreenBridge.AudioCheck/bin/Release/net10.0-windows/ScreenBridge.AudioCheck.exe'
foreach($file in @($agent,$probe,$listener,(Join-Path $audioStage 'ScreenBridge.MicApo.dll'))) { if(-not(Test-Path -LiteralPath $file)){throw ('Missing demo binary: '+$file)} }
New-Item -ItemType Directory -Path $audioOut|Out-Null
function Save-DemoJson([string]$Name,$Value) { [IO.File]::WriteAllText((Join-Path $audioOut $Name),($Value|ConvertTo-Json -Depth 12),[Text.UTF8Encoding]::new($false)) }
function Read-DemoInventory { $value=& $probe inventory; if($LASTEXITCODE -ne 0){throw 'Inventory failed.'}; return $value|ConvertFrom-Json }
function Read-DemoFx {
    $key=[Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\'+$EndpointId.Substring(17)+'\FxProperties')
    try { return @($key.GetValueNames()|Sort-Object|ForEach-Object{[pscustomobject]@{Name=$_;Kind=$key.GetValueKind($_).ToString();Data=$key.GetValue($_)}}) }
    finally {$key.Dispose()}
}
$before=Read-DemoInventory
if (@($before.captureDevices|Where-Object{ $_.id -eq $EndpointId -and $_.name -match 'fifine' }).Count -ne 1) {throw 'The original FIFINE microphone is unavailable.'}
$beforeFx=Read-DemoFx
Save-DemoJson 'before-inventory.json' $before
Save-DemoJson 'before-fx.json' $beforeFx
$result=[ordered]@{Completed=$false;DemoCompleted=$false;RegistryRestored=$false;DefaultsUnchanged=$false;EndpointIdentityUnchanged=$false;CaptureAfterRemovalVerified=$false;MicrophoneAudioSaved=$false;Error=$null;CleanupErrors=@()}
$cleanup=[Collections.Generic.List[string]]::new()
$process=$null;$listenProcess=$null
$monitorReady=$null;$monitorStop=$null;$nativeOriginalLevel=$null;$nativeAdjustedLevel=$null;$effectProcess=$null
$stopName='Local\ScreenBridge.AudioTrial.Stop.'+[guid]::NewGuid().ToString('N')
$stop=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$stopName)
try {
    if($NativeMonitor){
        $deviceState=(& $listener --devices)|ConvertFrom-Json
        $nativeOriginalLevel=($deviceState.RecordingState|Where-Object Id -eq $EndpointId).Volume
        $nativeAdjustedLevel=if($nativeOriginalLevel -lt 0.01){0.5}else{$nativeOriginalLevel}
        Save-DemoJson 'native-input-level.json' @{Original=$nativeOriginalLevel;Applied=$nativeAdjustedLevel;Restored=$false}
        & $listener --microphone-level $EndpointId ([float]$nativeAdjustedLevel).ToString([Globalization.CultureInfo]::InvariantCulture) *> (Join-Path $audioOut 'set-input-level.txt')
        if($LASTEXITCODE -ne 0){throw 'Could not prepare microphone volume.'}
        & $probe capture --endpoint $EndpointId --seconds 3 --out (Join-Path $audioOut 'before-capture.json')
        if($LASTEXITCODE -ne 0){throw 'Original microphone capture failed before attachment.'}
    }
    $process=Start-Process -FilePath $agent -ArgumentList @('--trial','90',$stopName) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $audioOut 'agent-stdout.txt') -RedirectStandardError (Join-Path $audioOut 'agent-stderr.txt')
    $null=$process.Handle
    $deadline=(Get-Date).AddSeconds(12)
    do {
        $statusText=& $agent --status 2> (Join-Path $audioOut 'status-stderr.txt')
        if($LASTEXITCODE -eq 0){$status=$statusText|ConvertFrom-Json;if($status.Attached){break}}
        if($process.HasExited){throw 'Temporary audio agent exited.'}
        Start-Sleep -Milliseconds 250
    } while((Get-Date) -lt $deadline)
    if(-not $status.Attached){throw 'Original microphone attachment failed.'}
    Save-DemoJson 'attached-status.json' $status
    if(-not $SkipInitialAudioRestart){
        Restart-Service audiosrv -Force
        Start-Sleep -Milliseconds 800
    }
    if($NativeMonitor){
        $eventId=[guid]::NewGuid().ToString('N')
        $readyName='Local\ScreenBridge.NativeMonitor.Ready.'+$eventId
        $monitorStopName='Local\ScreenBridge.NativeMonitor.Stop.'+$eventId
        $monitorReady=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$readyName)
        $monitorStop=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$monitorStopName)
        $listenerArguments=@('monitor','--endpoint',$EndpointId,'--seconds','45','--ready-event',$readyName,'--stop-event',$monitorStopName,'--out',('"'+(Join-Path $audioOut 'native-monitor.json')+'"'))
        $listenProcess=Start-Process -FilePath $probe -ArgumentList $listenerArguments -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $audioOut 'listener-stdout.txt') -RedirectStandardError (Join-Path $audioOut 'listener-stderr.txt')
        $null=$listenProcess.Handle
        if(-not $monitorReady.WaitOne(5000)){throw 'Native capture monitor did not become ready.'}
        Save-DemoJson 'listening.json' @{StartedUtc=[DateTime]::UtcNow;DurationSeconds=45;Microphone=$EndpointId;CaptureMode='Communications';NativeCapture=$true;RawCapture=$false;RawPlayback=$true;SeparateEffectPlayback=$false;MicrophoneAudioSaved=$false}
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $nextEffect=3.0;$effectCount=0
        while(-not $listenProcess.HasExited -and $timer.Elapsed.TotalSeconds -lt 48){
            if(Test-Path -LiteralPath (Join-Path $audioOut 'stop.request')){$monitorStop.Set()|Out-Null;break}
            if($timer.Elapsed.TotalSeconds -ge $nextEffect -and (-not $effectProcess -or $effectProcess.HasExited)){
                $effectCount++
                $effectDirectory=Join-Path $audioOut ('effect-'+$effectCount)
                $effectProcess=Start-Process -FilePath $listener -ArgumentList @('--live-tone',('"'+$effectDirectory+'"'),$EndpointId,'--trial-pid',$process.Id) -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $audioOut ('effect-'+$effectCount+'-stdout.txt')) -RedirectStandardError (Join-Path $audioOut ('effect-'+$effectCount+'-stderr.txt'))
                $null=$effectProcess.Handle
                $nextEffect=$timer.Elapsed.TotalSeconds+8
            }
            Start-Sleep -Milliseconds 200
        }
    } else {
        $listenerArguments=@('--listen-demo',('"'+$audioOut+'"'),$EndpointId)
        if($null -ne $RestoreMicrophoneVolume){$listenerArguments+=$RestoreMicrophoneVolume.ToString([Globalization.CultureInfo]::InvariantCulture)}
        $listenerArguments+=@('--trial-pid',$process.Id)
        $listenProcess=Start-Process -FilePath $listener -ArgumentList $listenerArguments -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $audioOut 'listener-stdout.txt') -RedirectStandardError (Join-Path $audioOut 'listener-stderr.txt')
    }
    $null=$listenProcess.Handle
    if(-not $listenProcess.WaitForExit(60000)){throw 'The live demonstration exceeded its bound.'}
    $listenProcess.WaitForExit()
    if($listenProcess.ExitCode -ne 0){throw 'Live monitoring failed; inspect listener-stderr.txt.'}
    $result.DemoCompleted=$true
} catch {$result.Error=$_.Exception.Message}
finally {
    if($listenProcess -and -not $listenProcess.HasExited){
        [IO.File]::WriteAllText((Join-Path $audioOut 'stop.request'),'stop')
        if($monitorStop){$monitorStop.Set()|Out-Null}
        if(-not $listenProcess.WaitForExit(6000)){Stop-Process -Id $listenProcess.Id -Force;$cleanup.Add('Listener required forced termination.')}
    }
    if($effectProcess -and -not $effectProcess.HasExited){$effectProcess.WaitForExit(16000)|Out-Null}
    $stop.Set()|Out-Null
    if($process){
        if(-not $process.WaitForExit(12000)){Stop-Process -Id $process.Id -Force;$cleanup.Add('Agent required forced termination.')}
        $process.WaitForExit()
        if($process.ExitCode -ne 0){$cleanup.Add('Agent exit: '+$process.ExitCode)}
    }
    try {
        & $agent --detach *> (Join-Path $audioOut 'detach.txt')
        if($LASTEXITCODE -ne 0){throw 'APO rollback failed.'}
        Restart-Service audiosrv -Force
        Start-Sleep -Milliseconds 800
        $after=Read-DemoInventory
        $afterFx=Read-DemoFx
        Save-DemoJson 'after-inventory.json' $after
        Save-DemoJson 'after-fx.json' $afterFx
        $result.RegistryRestored=($beforeFx|ConvertTo-Json -Depth 8 -Compress) -ceq ($afterFx|ConvertTo-Json -Depth 8 -Compress)
        $result.DefaultsUnchanged=($before.defaults|ConvertTo-Json -Compress) -ceq ($after.defaults|ConvertTo-Json -Compress)
        $result.EndpointIdentityUnchanged=@($after.captureDevices|Where-Object id -eq $EndpointId).Count -eq 1
        & $probe capture --endpoint $EndpointId --seconds 2 --out (Join-Path $audioOut 'after-capture.json')|Out-Null
        $result.CaptureAfterRemovalVerified=$LASTEXITCODE -eq 0
    } catch {$cleanup.Add($_.Exception.Message)}
    $stop.Dispose()
    if($monitorReady){$monitorReady.Dispose()};if($monitorStop){$monitorStop.Dispose()}
    if($null -ne $nativeOriginalLevel){
        try{
            $currentState=(& $listener --devices)|ConvertFrom-Json
            $currentLevel=($currentState.RecordingState|Where-Object Id -eq $EndpointId).Volume
            if([Math]::Abs($currentLevel-$nativeAdjustedLevel) -lt 0.005){
                & $listener --microphone-level $EndpointId ([float]$nativeOriginalLevel).ToString([Globalization.CultureInfo]::InvariantCulture) *> (Join-Path $audioOut 'restore-input-level.txt')
                if($LASTEXITCODE -ne 0){throw 'Could not restore microphone volume.'}
            }
            Save-DemoJson 'native-input-level.json' @{Original=$nativeOriginalLevel;Applied=$nativeAdjustedLevel;Restored=$true}
        }catch{$cleanup.Add($_.Exception.Message)}
    }
    $result.Completed=$true
    $result.CleanupErrors=@($cleanup.ToArray())
    Save-DemoJson 'result.json' $result
}
if($result.Error -or $cleanup.Count -gt 0 -or -not $result.RegistryRestored -or -not $result.DefaultsUnchanged -or -not $result.EndpointIdentityUnchanged -or -not $result.CaptureAfterRemovalVerified){throw 'Live demonstration failed; inspect its evidence directory.'}
