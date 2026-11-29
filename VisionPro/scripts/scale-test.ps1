[CmdletBinding()]
param(
    [string]$ExePath,
    [ValidateRange(1,2147483647)][int]$Rows = 1000000
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')
$root = Split-Path -Parent $PSScriptRoot
try {
    $exe = Get-VisionExecutable $root $ExePath
    $report = Join-Path (New-VisionEvidenceDirectory (Join-Path $root '.build/evidence') 'scale-test') 'scale-report.txt'
    $null = Invoke-VisionVerification -ExePath $exe -Report $report -Kind Scale -Rows $Rows
    $global:LASTEXITCODE = 0
    Write-Host "PASS scale verification: $report"
}
catch {
    $global:LASTEXITCODE = 1
    throw
}
