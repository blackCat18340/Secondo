[CmdletBinding()]
param(
    [ValidateSet('Prepare', 'Trial', 'Restore')][string]$Action = 'Prepare',
    [string]$EndpointId,
    [switch]$ReloadEndpoint,
    [switch]$ReloadMediaDevice,
    [switch]$ReloadAudioService,
    [switch]$UseEffectPackage,
    [switch]$UseDeviceComponent,
    [switch]$LegacySlots,
    [string]$ComponentInstanceId,
    [Parameter(Mandatory)][string]$SnapshotPath
)
$ErrorActionPreference = 'Stop'
$apoRoot = Split-Path -Parent $PSScriptRoot
$apoClassId = '{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}'
$apoProbe = Join-Path $apoRoot 'windows/tests/ScreenBridge.MicApoProbe/bin/x64/Release/ScreenBridge.MicApoProbe.exe'
$apoDll = Join-Path $apoRoot 'windows/native/ScreenBridge.MicApo/bin/x64/Release/ScreenBridge.MicApo.dll'
$apoClassPath = 'SOFTWARE\Classes\CLSID\' + $apoClassId
$apoRegistrationPath = 'SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\' + $apoClassId
$apoSnapshotFile = [IO.Path]::GetFullPath($SnapshotPath)
$apoOutput = Split-Path -Parent $apoSnapshotFile
$apoJournalFile = Join-Path $apoOutput 'trial-journal.jsonl'
$apoValueOptions = [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames
# The old "effect package association" was a Voice Clarity private property,
# not a generic Windows attachment mechanism. Preserve it unchanged. The
# component path uses documented SFX properties and device-relative HKR COM.
if ($UseEffectPackage) { throw 'Use -UseDeviceComponent with the companion extension INF instead of the old effect-package path.' }
# The first three are the composite slots this trial has used so far. The
# last two are the legacy LFX/GFX slots: on a composite endpoint Windows
# reads the multi-string CLSID lists and ignores the single ones, which is
# the documented reason the registry route fails on componentised drivers,
# and the community answer is to clear the lists and use these instead.
# They are read every run so a restore always has their original state.
$apoFxNames = @('{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5', '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},13', '{d3993a3f-99c2-4402-b5ec-a92a0367664b},5',
    '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},1', '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},2')
if ($LegacySlots -and $UseDeviceComponent) { throw 'Choose either the legacy LFX/GFX slots or the device component, not both.' }
function Get-EffectPackageInstance {
    $apoEnum = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey(
        'SYSTEM\CurrentControlSet\Enum\SWD\DRIVERENUM')
    if (-not $apoEnum) { return $null }
    try {
        foreach ($apoName in $apoEnum.GetSubKeyNames()) {
            $apoDevice = $apoEnum.OpenSubKey($apoName)
            try {
                if (@($apoDevice.GetValue('HardwareID')) -join ';' -like '*AUDIO_EFFECTPACK_MICPROBE*') {
                    return 'SWD\DRIVERENUM\' + $apoName
                }
            } finally { $apoDevice.Dispose() }
        }
    } finally { $apoEnum.Dispose() }
    return $null
}
if ($Action -ne 'Prepare') { Start-Transcript -LiteralPath (Join-Path $apoOutput 'trial-transcript.txt') -Append | Out-Null }

function Save-Json($Path, $Value) {
    $apoJsonPath = [IO.Path]::GetFullPath($Path)
    [IO.File]::WriteAllText($apoJsonPath, ($Value | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
}
function Save-Journal($Value) {
    $apoEntry = ($Value | ConvertTo-Json -Depth 8 -Compress) + [Environment]::NewLine
    $apoBytes = [Text.Encoding]::UTF8.GetBytes($apoEntry)
    $apoStream = [IO.FileStream]::new($apoJournalFile,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::Read,4096,[IO.FileOptions]::WriteThrough)
    try { $apoStream.Write($apoBytes,0,$apoBytes.Length); $apoStream.Flush($true) } finally { $apoStream.Dispose() }
}
function Read-Journal {
    $apoLines = [IO.File]::ReadAllLines($apoJournalFile,[Text.Encoding]::UTF8)
    $apoLastEntry = $null
    for ($apoLineIndex=0; $apoLineIndex -lt $apoLines.Length; $apoLineIndex++) {
        if ([string]::IsNullOrWhiteSpace($apoLines[$apoLineIndex])) { continue }
        try { $apoLastEntry = $apoLines[$apoLineIndex] | ConvertFrom-Json }
        catch { if ($apoLineIndex -ne $apoLines.Length-1) { throw 'Invalid recovery journal.' } }
    }
    if ($null -eq $apoLastEntry) { throw 'No complete recovery journal record was found.' }
    return $apoLastEntry
}
function Open-FxKey([string]$Guid, [bool]$Writable) {
    $apoRights = [Security.AccessControl.RegistryRights]::QueryValues -bor [Security.AccessControl.RegistryRights]::ReadPermissions
    if ($Writable) { $apoRights = $apoRights -bor [Security.AccessControl.RegistryRights]::SetValue }
    $apoPermissionMode = [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadSubTree
    if ($Writable) { $apoPermissionMode = [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree }
    $apoKeyPath = 'SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\' + $Guid + '\FxProperties'
    $apoOpenedKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($apoKeyPath,
        $apoPermissionMode, $apoRights)
    if ($null -eq $apoOpenedKey) { throw 'The existing capture effects key was not found; no key will be created.' }
    return $apoOpenedKey
}
function Read-Value($Key, [string]$Name) {
    if ($Key.GetValueNames() -notcontains $Name) { return [pscustomobject]@{ Name=$Name; Exists=$false; Kind=$null; Data=$null } }
    $apoKind = $Key.GetValueKind($Name).ToString()
    $apoData = $Key.GetValue($Name, $null, $apoValueOptions)
    if ($apoKind -eq 'Binary') { $apoData = [Convert]::ToBase64String($apoData) }
    return [pscustomobject]@{ Name=$Name; Exists=$true; Kind=$apoKind; Data=$apoData }
}
function Restore-Value($Key, $Value) {
    if (-not $Value.Exists) { $Key.DeleteValue($Value.Name, $false); return }
    $apoData = $Value.Data
    switch ($Value.Kind) {
        'Binary' { $apoData = [Convert]::FromBase64String($apoData) }
        'MultiString' { $apoData = [string[]]@($apoData) }
        'DWord' { $apoData = [int]$apoData }
        'QWord' { $apoData = [long]$apoData }
    }
    $Key.SetValue($Value.Name, $apoData, [Enum]::Parse([Microsoft.Win32.RegistryValueKind], [string]$Value.Kind))
}
function Equivalent($First, $Second) {
    return (($First | ConvertTo-Json -Compress -Depth 6) -ceq ($Second | ConvertTo-Json -Compress -Depth 6))
}
function Read-Inventory([string]$Name) {
    $apoInventoryFile = Join-Path $apoOutput $Name
    & $apoProbe inventory --out $apoInventoryFile
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inventory current recording endpoints.' }
    return Get-Content -LiteralPath $apoInventoryFile -Raw -Encoding UTF8 | ConvertFrom-Json
}
Add-Type -Namespace ScreenBridgeApo -Name Native -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct Protection { public byte Level; }
[DllImport("ntdll.dll")] public static extern int NtQueryInformationProcess(
    IntPtr process, int infoClass, ref Protection info, int length, out int returned);
[DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(
    int access, bool inherit, int id);
[DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
'@
function Test-AudioEngineProtected {
    # A protected host loads only code signed for it, so an unsigned APO is
    # accepted into the registry and then silently never loaded. Knowing
    # that before the trial saves an elevation, a registry write and a
    # device restart per attempt.
    #
    # Asked of the kernel rather than inferred from module enumeration:
    # audiodg returns a single nameless module on this machine, so a count
    # reads as neither enumerable nor blocked and decides it either way.
    # $null means the question could not be answered, which is not a no.
    $apoEngine = Get-Process audiodg -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $apoEngine) { return $null }
    $apoHandle = [ScreenBridgeApo.Native]::OpenProcess(0x1000, $false, $apoEngine.Id)
    if ($apoHandle -eq [IntPtr]::Zero) { return $null }
    try {
        $apoProtection = New-Object ScreenBridgeApo.Native+Protection
        $apoReturned = 0
        # 61 is ProcessProtectionInformation; the low three bits are the type.
        $apoStatus = [ScreenBridgeApo.Native]::NtQueryInformationProcess(
            $apoHandle, 61, [ref]$apoProtection, 1, [ref]$apoReturned)
        if ($apoStatus -ne 0 -or $apoReturned -lt 1) { return $null }
        return ($apoProtection.Level -band 0x07) -ne 0
    } finally { [ScreenBridgeApo.Native]::CloseHandle($apoHandle) | Out-Null }
}
function Require-Administrator {
    $apoIdentity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not ([Security.Principal.WindowsPrincipal]::new($apoIdentity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Trial and Restore require an elevated PowerShell session. Prepare makes no system changes.'
    }
}

if ($Action -eq 'Prepare') {
    if (Test-Path -LiteralPath $apoSnapshotFile) { throw 'Snapshot already exists; choose a new path to preserve rollback evidence.' }
    if ($EndpointId -notmatch '^\{0\.0\.1\.00000000\}\.([{}0-9a-fA-F-]{38})$') { throw 'An explicit capture endpoint ID is required.' }
    $apoGuid = ([guid]$Matches[1]).ToString('B')
    New-Item -ItemType Directory -Path $apoOutput -Force | Out-Null
    $apoInventory = Read-Inventory 'prepare-inventory.json'
    $apoDevice = @($apoInventory.captureDevices | Where-Object { $_.id -ieq $EndpointId })
    if ($apoDevice.Count -ne 1) { throw 'The chosen capture endpoint is not active.' }
    $apoKey = Open-FxKey $apoGuid $false
    try {
        $apoOriginal = @($apoFxNames | ForEach-Object { Read-Value $apoKey $_ })
        $apoAllOriginal = @($apoKey.GetValueNames() | Sort-Object | ForEach-Object { Read-Value $apoKey $_ })
        $apoOriginalSingle = $apoKey.GetValue('{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5', $null, $apoValueOptions)
        $apoSddl = $apoKey.GetAccessControl().GetSecurityDescriptorSddlForm([Security.AccessControl.AccessControlSections]::Access -bor [Security.AccessControl.AccessControlSections]::Owner -bor [Security.AccessControl.AccessControlSections]::Group)
    } finally { $apoKey.Dispose() }
    $apoPropertiesKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\' + $apoGuid + '\Properties')
    $apoMediaInstance = $null
    try {
        $apoParentIdentity = [string]$apoPropertiesKey.GetValue('{b3f8fa53-0004-438e-9003-51a46e139bfc},2')
        if ($apoParentIdentity -match '^\{[0-9]+\}\.(USB\\VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}[^\\]*\\[^\\]+)$') { $apoMediaInstance = $Matches[1] }
    } finally { $apoPropertiesKey.Dispose() }
    $apoComponent = $null
    $apoComponentDll = $null
    if ($UseDeviceComponent) {
        $apoPackage = if ($ComponentInstanceId) { $ComponentInstanceId } else { Get-EffectPackageInstance }
        if (-not $apoPackage) {
            throw 'No ScreenBridge APO component is installed.'
        }
        $apoComponentParent = (Get-PnpDeviceProperty -InstanceId $apoPackage -KeyName DEVPKEY_Device_Parent).Data
        $apoComponentHardware = (Get-PnpDeviceProperty -InstanceId $apoPackage -KeyName DEVPKEY_Device_HardwareIds).Data
        if ($apoComponentHardware -notcontains 'SWC\VEN_SBRG&AUDIO_EFFECTPACK_MICPROBE') { throw 'The selected component is not the probe hardware.' }
        if ($apoComponentParent -ine $apoMediaInstance) { throw 'APO component is not a child of the selected audio device.' }
        $apoComponentKey = Get-Item -LiteralPath ('HKLM:\SYSTEM\CurrentControlSet\Enum\' + $apoPackage)
        $apoComponentDriver = [string]$apoComponentKey.GetValue('Driver')
        $apoComponentCom = Get-Item -LiteralPath ('HKLM:\SYSTEM\CurrentControlSet\Control\Class\' + $apoComponentDriver + '\Classes\CLSID\' + $apoClassId + '\InprocServer32')
        $apoComponentDll = [string]$apoComponentCom.GetValue('')
        if (-not (Test-Path -LiteralPath $apoComponentDll)) { throw 'The device-relative APO DLL is missing.' }
        $apoComponent = $apoPackage
    }
    $apoComposite = @()
    if ($apoOriginal[1].Exists) { $apoComposite += @($apoOriginal[1].Data) }
    elseif ($apoOriginalSingle -and $apoOriginalSingle -ne [guid]::Empty.ToString('B')) { $apoComposite += $apoOriginalSingle }
    if ($apoComposite -contains $apoClassId) { throw 'This endpoint already references the probe class.' }
    if ($LegacySlots -and ($apoOriginal[3].Exists -or $apoOriginal[4].Exists)) {
        throw 'This endpoint already uses the legacy LFX/GFX slots; clearing them is not a single-variable trial.'
    }
    $apoComposite += $apoClassId
    $apoModes = @()
    if ($apoOriginal[2].Exists) { $apoModes += @($apoOriginal[2].Data) }
    foreach ($apoMode in @('{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}', '{98951333-B9CD-48B1-A0A3-FF40682D73F7}')) {
        if ($apoModes -notcontains $apoMode) { $apoModes += $apoMode }
    }
    $apoPlan = [ordered]@{
        Version=1; Purpose='Temporary development compatibility trial; not a production driver installer'; ClassId=$apoClassId
        EndpointId=$apoDevice[0].id; EndpointGuid=$apoGuid; EndpointName=$apoDevice[0].name
        MediaDeviceInstanceId=$apoMediaInstance
        DllPath=$apoDll; DllSha256=(Get-FileHash -LiteralPath $apoDll -Algorithm SHA256).Hash
        DllSignature=(Get-AuthenticodeSignature -LiteralPath $apoDll).Status.ToString()
        AudioEngineProtected=(Test-AudioEngineProtected)
        ProbePath=$apoProbe; ProbeSha256=(Get-FileHash -LiteralPath $apoProbe -Algorithm SHA256).Hash
        Defaults=$apoInventory.defaults; Original=$apoOriginal; AllOriginalEffects=$apoAllOriginal; OriginalSddl=$apoSddl
        AttachedAs=$(if ($UseDeviceComponent) { 'device-component' } elseif ($LegacySlots) { 'legacy-lfx-gfx' } else { 'legacy-clsid' })
        ComponentInstance=$apoComponent; ComponentDll=$apoComponentDll
        ComponentDllSha256=$(if ($apoComponentDll) { (Get-FileHash -LiteralPath $apoComponentDll -Algorithm SHA256).Hash } else { $null })
        Proposed=$(if ($LegacySlots) { @(
            # Clear the composite lists, which is what the engine reads
            # first, then put the class in the two slots it falls back to.
            [pscustomobject]@{Name=$apoFxNames[0];Exists=$false;Kind=$null;Data=$null},
            [pscustomobject]@{Name=$apoFxNames[1];Exists=$false;Kind=$null;Data=$null},
            [pscustomobject]@{Name=$apoFxNames[3];Exists=$true;Kind='String';Data=$apoClassId},
            [pscustomobject]@{Name=$apoFxNames[4];Exists=$true;Kind='String';Data=$apoClassId}
        ) } else { @(
            [pscustomobject]@{Name=$apoFxNames[0];Exists=$true;Kind='String';Data=$(if($apoOriginalSingle){$apoOriginalSingle}else{$apoClassId})},
            [pscustomobject]@{Name=$apoFxNames[1];Exists=$true;Kind='MultiString';Data=[string[]]$apoComposite},
            [pscustomobject]@{Name=$apoFxNames[2];Exists=$true;Kind='MultiString';Data=[string[]]$apoModes}
        ) })
        DoesNotChange=@('endpoint identity','default devices','voice application preferences','existing effect registrations','registry permissions','code integrity settings','audio service state')
        RestoreCommand='powershell -File scripts/test-mic-apo-device.ps1 -Action Restore -SnapshotPath "' + $apoSnapshotFile + '"'
    }
    Save-Json $apoSnapshotFile $apoPlan
    Write-Output "Prepared $($apoDevice[0].name): $apoSnapshotFile"
    return
}

Require-Administrator
$apoPlan = Get-Content -LiteralPath $apoSnapshotFile -Raw -Encoding UTF8 | ConvertFrom-Json
# Keep recovery usable for earlier journals even though the new HKR APO
# deliberately uses a different CLSID.
if ($Action -eq 'Restore' -and $apoPlan.ClassId -eq '{E892F20B-A0FE-4292-B5D6-7E4C322976A1}') {
    $apoClassId = $apoPlan.ClassId
    $apoClassPath = 'SOFTWARE\Classes\CLSID\' + $apoClassId
    $apoRegistrationPath = 'SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\' + $apoClassId
}
if ($apoPlan.Version -ne 1 -or $apoPlan.ClassId -cne $apoClassId -or $apoPlan.EndpointGuid -notmatch '^\{[0-9a-fA-F-]{36}\}$') { throw 'Invalid probe snapshot.' }
$apoGuid = ([guid]$apoPlan.EndpointGuid).ToString('B')
if ($apoPlan.EndpointId -ine ('{0.0.1.00000000}.' + $apoGuid)) { throw 'Snapshot capture endpoint identity mismatch.' }
if ($Action -eq 'Trial') {
    $apoProtected = Test-AudioEngineProtected
    if ($apoPlan.AttachedAs -ne 'device-component' -and $apoPlan.DllSignature -ne 'Valid' -and $apoProtected -eq $true) {
        throw ('The audio engine is a protected process and the probe DLL is ' +
            $apoPlan.DllSignature + '. It would be registered and then never loaded, ' +
            'so the trial cannot produce load evidence. Sign the DLL with a certificate ' +
            'the audio engine accepts, or run the trial on a build where audiodg is ' +
            'unprotected, before trying again.')
    }
    if ($apoPlan.DllPath -cne $apoDll -or $apoPlan.ProbePath -cne $apoProbe -or
        (Get-FileHash -LiteralPath $apoDll -Algorithm SHA256).Hash -cne $apoPlan.DllSha256 -or
        (Get-FileHash -LiteralPath $apoProbe -Algorithm SHA256).Hash -cne $apoPlan.ProbeSha256) { throw 'Build artifacts changed after Prepare.' }
    if ($apoPlan.AttachedAs -eq 'device-component' -and
        (Get-FileHash -LiteralPath $apoPlan.ComponentDll -Algorithm SHA256).Hash -cne $apoPlan.ComponentDllSha256) { throw 'Installed APO DLL changed after Prepare.' }
    foreach ($apoOurPath in @($apoClassPath,$apoRegistrationPath)) {
        $apoExisting = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($apoOurPath)
        if ($apoExisting) { $apoExisting.Dispose(); throw 'Probe registration already exists; restore the previous trial first.' }
    }
    if (Test-Path -LiteralPath $apoJournalFile) {
        $apoPreviousTrial = Read-Journal
        if (-not $apoPreviousTrial.Restored) { throw 'The prior journal requires Restore before another trial.' }
    }
}
$apoJournal = [ordered]@{Version=1;SnapshotPath=$apoSnapshotFile;EndpointEffectsWritten=$false;ComRegistered=$false;ApoRegistered=$false;EndpointReloadRequested=$false;ReloadDeviceInstanceId=$null;AudioServiceRestarted=$false;Restored=$false}
if ($Action -eq 'Restore') {
    if (-not (Test-Path -LiteralPath $apoJournalFile)) { throw 'No trial journal exists; refusing an unrelated registry cleanup.' }
    $apoSavedJournal = Read-Journal
    if ($apoSavedJournal.SnapshotPath -cne $apoSnapshotFile) { throw 'Trial journal snapshot mismatch.' }
    foreach ($apoField in @('EndpointEffectsWritten','ComRegistered','ApoRegistered','EndpointReloadRequested','AudioServiceRestarted')) { $apoJournal[$apoField] = [bool]$apoSavedJournal.$apoField }
    $apoJournal.ReloadDeviceInstanceId = $apoSavedJournal.ReloadDeviceInstanceId
    if ($apoJournal.ReloadDeviceInstanceId -and $apoJournal.ReloadDeviceInstanceId -cne $apoPlan.MediaDeviceInstanceId -and
        $apoJournal.ReloadDeviceInstanceId -ine ('SWD\MMDEVAPI\' + $apoPlan.EndpointId)) { throw 'Invalid recovery reload device.' }
}
$apoKey = $null
$apoTrialError = $null
$apoRestoreErrors = [Collections.Generic.List[string]]::new()
$apoTraceStarted = $false
$apoCaptureProcess = $null
$apoReadyEvent = $null
$apoStartEvent = $null
$apoResult = [ordered]@{EndpointName=$apoPlan.EndpointName;RealMicrophoneApoLoadVerified=$false;RegistryRestored=$false;RegistryPermissionsUnchanged=$false;DefaultsUnchanged=$false;EndpointIdentityUnchanged=$false;CaptureAfterRemovalVerified=$false;RuntimeInstancesPending=$null;Error=$null;RestoreErrors=@()}
try {
    $apoKey = Open-FxKey $apoGuid $true
    if ($Action -eq 'Trial') {
        foreach ($apoValue in $apoPlan.Original) {
            if (-not (Equivalent (Read-Value $apoKey $apoValue.Name) $apoValue)) { throw 'Endpoint effects changed since Prepare; regenerate the plan.' }
        }
        Save-Journal $apoJournal
        if ($apoPlan.AttachedAs -ne 'device-component') {
            $apoJournal.ComRegistered = $true; Save-Journal $apoJournal
            $apoCom = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey($apoClassPath + '\InprocServer32')
            try { $apoCom.SetValue('', $apoDll); $apoCom.SetValue('ThreadingModel','Both') } finally { $apoCom.Dispose() }
        }
        # Two providers, because they answer different questions. Ours says
        # what our APO did; Microsoft-Windows-Audio says what the engine
        # tried to do -- and "did audiodg ever ask for this class" is the
        # question every zero counter so far has been unable to settle.
        $apoProviderFile = Join-Path $apoOutput 'providers.txt'
        Set-Content -LiteralPath $apoProviderFile -Encoding ascii -Value @(
            '"{60F95B2E-4335-47F8-A14F-D4776381C28F}" 0xffffffffffffffff 5 ScreenBridgeMicApo',
            '"{AE4BD3BE-F36F-45B6-8D21-BDD6FB832853}" 0xffffffffffffffff 5 Microsoft-Windows-Audio')
        & logman.exe start ScreenBridgeMicApoPhase1 -pf $apoProviderFile -o (Join-Path $apoOutput 'apo-load.etl') -ets
        $apoTraceStarted = $LASTEXITCODE -eq 0
        if ($apoPlan.AttachedAs -ne 'device-component') {
            $apoJournal.ApoRegistered = $true; Save-Journal $apoJournal
            & $apoProbe register --out (Join-Path $apoOutput 'sdk-registration.json')
            if ($LASTEXITCODE -ne 0) { throw 'Windows SDK APO registration failed.' }
        }
        $apoJournal.EndpointEffectsWritten = $true; Save-Journal $apoJournal
        foreach ($apoValue in $apoPlan.Proposed) { Restore-Value $apoKey $apoValue }
        if ($ReloadEndpoint -or $ReloadMediaDevice) {
            $apoReloadInstance = 'SWD\MMDEVAPI\' + $apoPlan.EndpointId
            if ($ReloadMediaDevice) {
                if (-not $apoPlan.MediaDeviceInstanceId) { throw 'No verified USB audio interface identity exists in the snapshot.' }
                $apoReloadInstance = $apoPlan.MediaDeviceInstanceId
            }
            $apoJournal.ReloadDeviceInstanceId = $apoReloadInstance
            $apoJournal.EndpointReloadRequested = $true; Save-Journal $apoJournal
            & pnputil.exe /restart-device $apoReloadInstance
            if ($LASTEXITCODE -ne 0) { throw "Target endpoint reload failed: $LASTEXITCODE" }
            Start-Sleep -Milliseconds 700
            $apoKey.Dispose(); $apoKey = Open-FxKey $apoGuid $true
        }
        Save-Json (Join-Path $apoOutput 'during-effects.json') @($apoKey.GetValueNames() | Sort-Object | ForEach-Object { Read-Value $apoKey $_ })
        Save-Json (Join-Path $apoOutput 'engine-load.json') @{loadedOutsideProbeProcess=$false;capturePacketsReceived=$false}
        if ($ReloadAudioService) {
            # Counters must exist before restarting audio. Otherwise another
            # recorder can cause APO initialization before the probe is ready,
            # yielding a false negative even when the APO actually processes.
            $apoEventId=[guid]::NewGuid().ToString('N')
            $apoReadyName='Local\ScreenBridgeMicApoReady.' + $apoEventId
            $apoStartName='Local\ScreenBridgeMicApoStart.' + $apoEventId
            $apoReadyEvent=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$apoReadyName)
            $apoStartEvent=[Threading.EventWaitHandle]::new($false,[Threading.EventResetMode]::ManualReset,$apoStartName)
            $apoProbeArgs=@('probe-load','--endpoint',$apoPlan.EndpointId,'--seconds','3','--out',('"'+(Join-Path $apoOutput 'engine-load.json')+'"'),
                '--ready-event',$apoReadyName,'--start-event',$apoStartName)
            $apoCaptureStart=@{FilePath=$apoProbe;ArgumentList=$apoProbeArgs;WindowStyle='Hidden';PassThru=$true;
                RedirectStandardOutput=(Join-Path $apoOutput 'probe-stdout.txt');RedirectStandardError=(Join-Path $apoOutput 'probe-stderr.txt')}
            $apoCaptureProcess=Start-Process @apoCaptureStart
            # Cache the native process handle before exit; Windows PowerShell
            # can otherwise expose a null ExitCode for Start-Process -PassThru.
            $null=$apoCaptureProcess.Handle
            if (-not $apoReadyEvent.WaitOne(5000)) { throw 'Probe counters were not ready before graph restart.' }
            $apoJournal.AudioServiceRestarted=$true; Save-Journal $apoJournal
            Restart-Service audiosrv -Force
            Start-Sleep -Milliseconds 1500
            $apoKey.Dispose(); $apoKey=Open-FxKey $apoGuid $true
            Save-Json (Join-Path $apoOutput 'during-effects.json') @($apoKey.GetValueNames() | Sort-Object | ForEach-Object { Read-Value $apoKey $_ })
            $apoStartEvent.Set() | Out-Null
            if (-not $apoCaptureProcess.WaitForExit(10000)) { throw 'Probe capture did not finish.' }
            $apoCaptureProcess.WaitForExit()
            $apoCaptureExit=$apoCaptureProcess.ExitCode
        } else {
            & $apoProbe probe-load --endpoint $apoPlan.EndpointId --seconds 3 --out (Join-Path $apoOutput 'engine-load.json')
            $apoCaptureExit=$LASTEXITCODE
        }
        if (Test-Path -LiteralPath (Join-Path $apoOutput 'engine-load.json')) {
            $apoCapture = Get-Content -LiteralPath (Join-Path $apoOutput 'engine-load.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            $apoLiveInventory = Read-Inventory 'during-inventory.json'
            $apoResult.RealMicrophoneApoLoadVerified = [bool]($apoCapture.loadedOutsideProbeProcess -and $apoCapture.capturePacketsReceived -and
                @($apoLiveInventory.audioEngineProcesses | Where-Object { $_.processId -eq $apoCapture.apoProcessId }).Count -eq 1)
        }
        if ($apoCaptureExit -ne 0 -or -not $apoResult.RealMicrophoneApoLoadVerified) { throw 'No realtime APO processing evidence from audiodg.exe; this trial is not a load pass.' }
    }
} catch {
    $apoTrialError = $_.Exception.Message
    $apoResult.Error = $apoTrialError
} finally {
    try { if ($apoCaptureProcess -and -not $apoCaptureProcess.HasExited) { $apoCaptureProcess.Kill(); $apoCaptureProcess.WaitForExit() } }
    catch { $apoRestoreErrors.Add($_.Exception.Message) }
    if ($apoReadyEvent) { $apoReadyEvent.Dispose() }
    if ($apoStartEvent) { $apoStartEvent.Dispose() }
    if ($apoTraceStarted) { & logman.exe stop ScreenBridgeMicApoPhase1 -ets }
    if ($apoJournal.EndpointEffectsWritten) {
        try {
            if ($null -eq $apoKey) { $apoKey = Open-FxKey $apoGuid $true }
            foreach ($apoValue in $apoPlan.Original) {
                try {
                    $apoCurrent = Read-Value $apoKey $apoValue.Name
                    if (Equivalent $apoCurrent $apoValue) { continue }
                    $apoExpected = @($apoPlan.Proposed | Where-Object { $_.Name -ceq $apoValue.Name })[0]
                    if (-not (Equivalent $apoCurrent $apoValue) -and -not (Equivalent $apoCurrent $apoExpected)) {
                        throw "Concurrent endpoint change: $($apoValue.Name). Preserve snapshot and inspect before restoring."
                    }
                    Restore-Value $apoKey $apoValue
                } catch { $apoRestoreErrors.Add($_.Exception.Message) }
            }
        } catch { $apoRestoreErrors.Add($_.Exception.Message) }
    }
    if ($apoJournal.ComRegistered) {
        try { [Microsoft.Win32.Registry]::LocalMachine.DeleteSubKeyTree($apoClassPath,$false) }
        catch { $apoRestoreErrors.Add($_.Exception.Message) }
    }
    if ($apoJournal.ApoRegistered) {
        try {
            $apoRemainingRegistration = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($apoRegistrationPath)
            if ($apoRemainingRegistration) {
                $apoRemainingRegistration.Dispose()
                & $apoProbe unregister --out (Join-Path $apoOutput 'sdk-unregistration.json')
                if ($LASTEXITCODE -ne 0) { throw 'Windows SDK APO unregistration failed.' }
            }
        }
        catch { $apoRestoreErrors.Add($_.Exception.Message) }
    }
    if ($apoKey) { $apoKey.Dispose() }
    if ($apoJournal.AudioServiceRestarted) {
        try {
            Restart-Service audiosrv -Force
            Start-Sleep -Milliseconds 1500
        } catch { $apoRestoreErrors.Add($_.Exception.Message) }
    }
    if ($apoJournal.EndpointReloadRequested) {
        try {
            $apoReloadInstance = $apoJournal.ReloadDeviceInstanceId
            if (-not $apoReloadInstance) { $apoReloadInstance = 'SWD\MMDEVAPI\' + $apoPlan.EndpointId }
            & pnputil.exe /restart-device $apoReloadInstance
            if ($LASTEXITCODE -ne 0) { throw "Endpoint reload after removal failed: $LASTEXITCODE" }
            Start-Sleep -Milliseconds 700
        } catch { $apoRestoreErrors.Add($_.Exception.Message) }
    }
    try {
        $apoRestoredKey = Open-FxKey $apoGuid $false
        try {
            $apoRestoredEffects = @($apoRestoredKey.GetValueNames() | Sort-Object | ForEach-Object { Read-Value $apoRestoredKey $_ })
            $apoResult.RegistryRestored = Equivalent $apoRestoredEffects $apoPlan.AllOriginalEffects
            $apoResult.RegistryPermissionsUnchanged = $apoRestoredKey.GetAccessControl().GetSecurityDescriptorSddlForm([Security.AccessControl.AccessControlSections]::Access -bor [Security.AccessControl.AccessControlSections]::Owner -bor [Security.AccessControl.AccessControlSections]::Group) -ceq $apoPlan.OriginalSddl
        } finally { $apoRestoredKey.Dispose() }
        foreach ($apoOurPath in @($apoClassPath,$apoRegistrationPath)) {
            $apoRemaining = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($apoOurPath)
            if ($apoRemaining) { $apoRemaining.Dispose(); $apoResult.RegistryRestored = $false; $apoRestoreErrors.Add("Registration remains: $apoOurPath") }
        }
        $apoAfter = Read-Inventory 'after-inventory.json'
        $apoResult.DefaultsUnchanged = Equivalent $apoAfter.defaults $apoPlan.Defaults
        $apoResult.EndpointIdentityUnchanged = @($apoAfter.captureDevices | Where-Object { $_.id -ieq $apoPlan.EndpointId -and $_.name -ceq $apoPlan.EndpointName }).Count -eq 1
        & $apoProbe capture --endpoint $apoPlan.EndpointId --seconds 3 --out (Join-Path $apoOutput 'after-removal-capture.json')
        $apoResult.CaptureAfterRemovalVerified = $LASTEXITCODE -eq 0
        for ($apoAttempt=0; $apoAttempt -lt 6; $apoAttempt++) {
            & $apoProbe probe-status --out (Join-Path $apoOutput 'runtime-after-removal.json')
            if ($LASTEXITCODE -ne 0) { throw 'Cannot verify remaining runtime APO objects.' }
            $apoRuntime = Get-Content -LiteralPath (Join-Path $apoOutput 'runtime-after-removal.json') -Raw -Encoding UTF8 | ConvertFrom-Json
            $apoResult.RuntimeInstancesPending = [bool]($apoRuntime.activeInstances -gt 0 -or $apoRuntime.activeLocks -gt 0)
            if (-not $apoResult.RuntimeInstancesPending) { break }
            Start-Sleep -Milliseconds 300
        }
    } catch { $apoRestoreErrors.Add($_.Exception.Message) }
    $apoJournal.Restored = $apoResult.RegistryRestored -and $apoResult.RegistryPermissionsUnchanged
    $apoResult.RestoreErrors = @($apoRestoreErrors.ToArray())
    Save-Journal $apoJournal
    Save-Json (Join-Path $apoOutput 'trial-result.json') $apoResult
}
if (-not $apoResult.RegistryRestored -or -not $apoResult.RegistryPermissionsUnchanged -or -not $apoResult.DefaultsUnchanged -or
    -not $apoResult.EndpointIdentityUnchanged -or -not $apoResult.CaptureAfterRemovalVerified -or
    $apoResult.RuntimeInstancesPending -or $apoRestoreErrors.Count -gt 0) { throw 'Post-trial state verification failed; inspect trial-result.json and preserve the snapshot.' }
if ($apoTrialError) { throw $apoTrialError }
Get-Content -LiteralPath (Join-Path $apoOutput 'trial-result.json') -Encoding UTF8
