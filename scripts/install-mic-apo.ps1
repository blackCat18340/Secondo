[CmdletBinding()]
param(
    [ValidateSet('Status','Install','PrepareUpgrade','Remove')][string]$Action='Status',
    [string]$BinaryDirectory=''
)
$ErrorActionPreference='Stop'
if (-not $BinaryDirectory) { $BinaryDirectory=Join-Path (Split-Path -Parent $PSScriptRoot) 'app\audio-agent' }
$audioDirectory=[IO.Path]::GetFullPath($BinaryDirectory)
$audioExe=Join-Path $audioDirectory 'ScreenBridge.AudioAgent.exe'
$audioDll=Join-Path $audioDirectory 'ScreenBridge.MicApo.dll'
$audioServiceName='ScreenBridgeAudio'
$audioCommand='"'+$audioExe+'" --service'
$audioService=Get-Service -Name $audioServiceName -ErrorAction SilentlyContinue
if ($Action -eq 'Status') {
    if ($audioService -and $audioService.Status -eq 'Running' -and (Test-Path -LiteralPath $audioExe)) {
        & $audioExe --status
        if ($LASTEXITCODE -ne 0) { throw 'The audio service did not return a valid status.' }
    } else { [pscustomobject]@{Available=$false;ServiceInstalled=[bool]$audioService;Attached=$false} | ConvertTo-Json }
    return
}
$audioIdentity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (-not ([Security.Principal.WindowsPrincipal]::new($audioIdentity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Audio installation requires the same administrator permission as ScreenBridge Setup.'
}
if ($audioService) {
    $audioInstalledService=Get-CimInstance Win32_Service -Filter "Name='ScreenBridgeAudio'"
    if ($audioInstalledService.PathName -ine $audioCommand) { throw 'Another path owns ScreenBridgeAudio; it was preserved.' }
}
if ($Action -in @('PrepareUpgrade','Remove')) {
    if ($audioService -and $audioService.Status -ne 'Stopped') {
        Stop-Service -Name $audioServiceName
        $audioService.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(20))
    }
    $audioHadRegistration=Test-Path -LiteralPath 'HKLM:\SOFTWARE\Classes\CLSID\{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}'
    if (Test-Path -LiteralPath $audioExe) {
        & $audioExe --detach
        if ($LASTEXITCODE -ne 0) { throw 'Microphone effect rollback failed; the audio recovery journal was preserved.' }
    } elseif ($audioHadRegistration) { throw 'The audio recovery executable is missing; registration was preserved.' }
    if ($audioHadRegistration) {
        Restart-Service -Name audiosrv -Force
        (Get-Service audiosrv).WaitForStatus('Running',[TimeSpan]::FromSeconds(15))
    }
    if ($Action -eq 'Remove' -and $audioService) {
        & sc.exe delete $audioServiceName | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'Audio service deletion failed.' }
    }
    return
}
foreach ($audioFile in @($audioExe,$audioDll)) { if (-not (Test-Path -LiteralPath $audioFile)) { throw ('Missing audio payload: '+$audioFile) } }
if (-not $audioService) {
    New-Service -Name $audioServiceName -BinaryPathName $audioCommand -DisplayName 'ScreenBridge Microphone Audio' -StartupType Automatic -DependsOn 'AudioEndpointBuilder' | Out-Null
}
& sc.exe failure $audioServiceName reset= 86400 actions= restart/3000/restart/10000/restart/30000 | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Audio service recovery configuration failed.' }
& sc.exe failureflag $audioServiceName 1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Audio service failure recovery could not be enabled.' }
Start-Service -Name $audioServiceName
(Get-Service -Name $audioServiceName).WaitForStatus('Running',[TimeSpan]::FromSeconds(20))
& $audioExe --status
if ($LASTEXITCODE -ne 0) { throw 'Audio service readiness verification failed.' }
Restart-Service -Name audiosrv -Force
(Get-Service audiosrv).WaitForStatus('Running',[TimeSpan]::FromSeconds(15))
