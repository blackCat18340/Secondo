# Compatibility entry point for the current service-owned v2 transport.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EndpointId,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$StageDirectory='artifacts/mic-apo-takeover-agent-stage-20261021'
)
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'test-mic-apo-service.ps1') -EndpointId $EndpointId -OutputDirectory $OutputDirectory -StageDirectory $StageDirectory
