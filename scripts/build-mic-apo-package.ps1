[CmdletBinding()]
param([string]$OutputDirectory = 'artifacts/mic-apo-component-package-20261021')
$ErrorActionPreference = 'Stop'
$apoRoot = Split-Path -Parent $PSScriptRoot
$apoOutput = [IO.Path]::GetFullPath((Join-Path $apoRoot $OutputDirectory))
if (Test-Path -LiteralPath $apoOutput) { throw 'Use a new directory to preserve the previous package.' }
& (Join-Path $PSScriptRoot 'build-mic-apo-probe.ps1') -OutputDirectory ($OutputDirectory + '-offline')
if ($LASTEXITCODE -ne 0) { throw 'APO build failed.' }
$apoCert = @(Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -eq 'CN=ScreenBridge MicApo Test' -and $_.HasPrivateKey } | Sort-Object NotAfter -Descending)[0]
if (-not $apoCert) { throw 'The development signing certificate is missing.' }
$apoKit = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin\10.0.26100.0'
$apoSignTool = Join-Path $apoKit 'x64\signtool.exe'
$apoInf2Cat = Join-Path $apoKit 'x86\Inf2Cat.exe'
New-Item -ItemType Directory -Path $apoOutput | Out-Null
foreach ($apoInf in @('ScreenBridge.MicApo.inf','ScreenBridge.MicApo.Extension.inf')) {
    Copy-Item -LiteralPath (Join-Path $apoRoot ('windows/native/ScreenBridge.MicApo/' + $apoInf)) -Destination $apoOutput
}
Copy-Item -LiteralPath (Join-Path $apoRoot 'windows/native/ScreenBridge.MicApo/bin/x64/Release/ScreenBridge.MicApo.dll') -Destination $apoOutput
& $apoSignTool sign /fd SHA256 /sha1 $apoCert.Thumbprint (Join-Path $apoOutput 'ScreenBridge.MicApo.dll')
if ($LASTEXITCODE -ne 0) { throw 'Development DLL signing failed.' }
& $apoInf2Cat ('/driver:' + $apoOutput) /os:10_GE_X64 /uselocaltime
if ($LASTEXITCODE -ne 0) { throw 'INF package validation/catalog generation failed.' }
foreach ($apoCat in @('ScreenBridge.MicApo.cat','ScreenBridge.MicApo.Extension.cat')) {
    & $apoSignTool sign /fd SHA256 /sha1 $apoCert.Thumbprint (Join-Path $apoOutput $apoCat)
    if ($LASTEXITCODE -ne 0) { throw ('Development catalog signing failed: ' + $apoCat) }
}
Export-Certificate -Cert $apoCert -FilePath (Join-Path $apoOutput 'ScreenBridge.MicApo.Test.cer') | Out-Null
$apoFiles = @(Get-ChildItem -LiteralPath $apoOutput -File | Sort-Object Name | ForEach-Object {
    [pscustomobject]@{Name=$_.Name;Sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
})
$apoManifest = [ordered]@{Schema=1;Purpose='Development pass-through APO trial';ClassId='{974E8C7F-1B61-4352-AE25-0B2940BC6BE4}';HardwareId='USB\VID_3142&PID_0688&MI_00';CertificateThumbprint=$apoCert.Thumbprint;Files=$apoFiles}
[IO.File]::WriteAllText((Join-Path $apoOutput 'package.json'), ($apoManifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
Write-Output ('Development APO package: ' + $apoOutput)
