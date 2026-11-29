# Shared CLI invocation for build, test, benchmark, soak and UI verification.
function New-VisionEvidenceDirectory([string]$Root, [string]$Name) {
    $path = Join-Path ([IO.Path]::GetFullPath($Root)) ($Name + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
    New-Item -ItemType Directory -Path $path -Force -ErrorAction Stop | Out-Null
    return $path
}

function Get-VisionExecutable([string]$Root, [string]$ExePath) {
    if (-not $ExePath) {
        $ExePath = Join-Path $Root 'src/Vision.App/bin/Release/net10.0-windows/win-x64/VisionPro.exe'
    }
    $resolved = (Resolve-Path -LiteralPath $ExePath -ErrorAction Stop).Path
    if (-not (Test-Path -LiteralPath $resolved -PathType Leaf) -or
        [IO.Path]::GetFileName($resolved) -ne 'VisionPro.exe') {
        throw "Expected VisionPro.exe: $resolved"
    }
    $bridge = Join-Path (Split-Path -Parent $resolved) 'VisionPro.Native.dll'
    if (-not (Test-Path -LiteralPath $bridge -PathType Leaf)) { throw "Native bridge missing: $bridge" }
    return $resolved
}

function Get-VisionFixtures([string]$Root, [string]$ExePath, [string]$Fixtures) {
    if (-not $Fixtures) {
        $examples = Join-Path (Split-Path -Parent $ExePath) 'examples'
        if (Test-Path -LiteralPath $examples -PathType Container) { $Fixtures = $examples }
        else { $Fixtures = Join-Path $Root '.build/native' }
    }
    $resolved = (Resolve-Path -LiteralPath $Fixtures -ErrorAction Stop).Path
    foreach ($file in @('quality_codes_fixture.png','quality_codes_undecoded.png')) {
        if (-not (Test-Path -LiteralPath (Join-Path $resolved $file) -PathType Leaf)) {
            throw "Native test fixture missing: $resolved/$file. Build and run CTest first."
        }
    }
    return $resolved
}

function Quote-VisionArgument([string]$Value) {
    # Paths may contain spaces. Windows file paths cannot contain double quotes.
    # Trim the terminal separator for directory paths so it cannot escape the closing quote.
    if ($Value.Contains('"')) { throw 'Unexpected double quote in process argument.' }
    $Value = $Value -replace '(\\+)$', '$1$1'
    return ('"' + $Value + '"')
}

function Invoke-VisionVerification {
    param(
        [Parameter(Mandatory=$true)][string]$ExePath,
        [Parameter(Mandatory=$true)][string]$Report,
        [Parameter(Mandatory=$true)][ValidateSet('Test','Benchmark','Soak','Scale','UI')][string]$Kind,
        [ValidateRange(1,1000000)][int]$Cycles = 100,
        [ValidateRange(1,172800)][int]$Seconds = 28800,
        [ValidateRange(1,2147483647)][int]$Rows = 1000000,
        [string]$Fixtures
    )
    $Report = [IO.Path]::GetFullPath($Report)
    if (Test-Path -LiteralPath $Report) { throw "Refusing to overwrite verification report: $Report" }
    New-Item -ItemType Directory -Path (Split-Path -Parent $Report) -Force | Out-Null
    $arguments = switch ($Kind) {
        'Test'      { @('--self-test',(Quote-VisionArgument $Report),"$Cycles",(Quote-VisionArgument $Fixtures)) }
        'Benchmark' { @('--self-test',(Quote-VisionArgument $Report),"$Cycles",(Quote-VisionArgument $Fixtures)) }
        'Soak'      { @('--soak-test',(Quote-VisionArgument $Report),"$Seconds") }
        'Scale'     { @('--scale-test',(Quote-VisionArgument $Report),"$Rows") }
        'UI'        { @('--ui-test',(Quote-VisionArgument $Report)) }
    }
    $parameters = @{
        FilePath = $ExePath; ArgumentList = $arguments; WorkingDirectory = (Split-Path -Parent $ExePath)
        Wait = $true; PassThru = $true
    }
    if ($Kind -ne 'UI') { $parameters.WindowStyle = 'Hidden' }
    $process = Start-Process @parameters
    if (-not (Test-Path -LiteralPath $Report -PathType Leaf)) {
        throw "$Kind verification produced no report (exit $($process.ExitCode)): $Report"
    }
    $reportText = Get-Content -LiteralPath $Report -Raw -Encoding UTF8
    if ($Kind -in @('Test','Benchmark','Scale')) { $valid = $reportText -match '(?m)^TOTAL PASS=[1-9][0-9]*; FAIL=0\r?$' }
    else { $valid = $reportText -match '(?m)^PASS ' }
    if ($Kind -eq 'Benchmark') { $valid = $valid -and ($reportText -match '(?m)^BENCH total_s=') -and ($reportText -match "mismatched=0; persisted=$Cycles(?:\r?\n|$)") }
    if ($Kind -eq 'Scale') { $valid = $valid -and ($reportText -match '(?m)^SCALE rows=') }
    if ($process.ExitCode -ne 0 -or -not $valid -or $reportText -match '(?m)^FAIL ') {
        throw "$Kind verification failed or incomplete (exit $($process.ExitCode)): $Report"
    }
    Write-Host "PASS $Kind verification: $Report"
    return $Report
}

