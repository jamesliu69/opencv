[CmdletBinding()]
param(
    [string]$OpenCvBuild,
    [string]$OutputRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'),
    [ValidateRange(1,32)][int]$Jobs = 6,
    [ValidateRange(1,1000000)][int]$Cycles = 100
)
$ErrorActionPreference = 'Stop'
& (Join-Path (Split-Path -Parent $PSScriptRoot) 'build-windows.ps1') -Mode Build -OpenCvBuild $OpenCvBuild -OutputRoot $OutputRoot -Jobs $Jobs -Cycles $Cycles
