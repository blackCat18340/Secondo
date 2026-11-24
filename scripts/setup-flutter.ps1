[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$sdk = Join-Path $projectRoot '.tools\flutter'
$revision = '737ba8f885dc774b53b442759999a312c9461e4e'
if (-not (Test-Path -LiteralPath (Join-Path $sdk 'bin\flutter.bat'))) {
    git clone --depth 1 --branch 3.47.8 https://github.com/flutter/flutter.git $sdk
    if ($LASTEXITCODE -ne 0) { throw 'Flutter SDK download failed.' }
}
$actual = git -C $sdk rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $actual -ne $revision) {
    throw 'Flutter SDK must be version 3.47.8. Existing SDK was left unchanged.'
}
$env:PUB_CACHE = Join-Path $projectRoot '.tools\pub-cache'
& (Join-Path $sdk 'bin\flutter.bat') --version
if ($LASTEXITCODE -ne 0) { throw 'Flutter SDK initialization failed.' }
