[CmdletBinding()]
param([string]$OutputDirectory = 'artifacts/mic-apo-phase1')
$ErrorActionPreference = 'Stop'
$apoProjectRoot = Split-Path -Parent $PSScriptRoot
$apoVswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$apoMsbuild = & $apoVswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\amd64\MSBuild.exe' | Select-Object -First 1
if (-not $apoMsbuild) { throw 'Visual Studio C++ Build Tools were not found.' }
foreach ($apoProject in @('windows/native/ScreenBridge.MicApo/ScreenBridge.MicApo.vcxproj', 'windows/tests/ScreenBridge.MicApoProbe/ScreenBridge.MicApoProbe.vcxproj')) {
    & $apoMsbuild (Join-Path $apoProjectRoot $apoProject) /p:Configuration=Release /p:Platform=x64 /m:1 /nr:false /v:minimal
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $apoProject" }
}
$apoOutput = [IO.Path]::GetFullPath((Join-Path $apoProjectRoot $OutputDirectory))
New-Item -ItemType Directory -Path $apoOutput -Force | Out-Null
$apoProbe = Join-Path $apoProjectRoot 'windows/tests/ScreenBridge.MicApoProbe/bin/x64/Release/ScreenBridge.MicApoProbe.exe'
$apoDll = Join-Path $apoProjectRoot 'windows/native/ScreenBridge.MicApo/bin/x64/Release/ScreenBridge.MicApo.dll'
& $apoProbe selftest --dll $apoDll --out (Join-Path $apoOutput 'offline.json') | Set-Content -LiteralPath (Join-Path $apoOutput 'offline.txt') -Encoding UTF8
if ($LASTEXITCODE -ne 0) { throw 'Offline pass-through contract tests failed.' }
Get-Content -LiteralPath (Join-Path $apoOutput 'offline.json') -Encoding UTF8
