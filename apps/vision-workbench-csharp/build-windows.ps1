[CmdletBinding()]
param(
    [string]$OutputRoot = (Join-Path $PSScriptRoot 'dist'),
    [string]$BuildRoot = (Join-Path $PSScriptRoot '.build'),
    [string]$OpenCvBuild,
    [ValidateRange(1,32)][int]$Jobs = 6
)

$ErrorActionPreference = 'Stop'
$env:VSLANG = '1033'

# 傳遞原始退出碼，在任何建置環節失敗時停止封裝。
function Invoke-BuildStep([string]$Command, [string[]]$Arguments) {
    & $Command @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Command 結束碼為 $LASTEXITCODE" }
}

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { throw '需要已安裝 C++ 桌面開發工具的 Visual Studio。' }
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw '找不到 Visual Studio 的 MSVC x64 工具。' }
& (Join-Path $vs 'Common7\Tools\Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation | Out-Host
$vsCmake = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake'
$cmake = (Get-Command cmake.exe -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $cmake) { $cmake = Join-Path $vsCmake 'CMake\bin\cmake.exe' }
$ninja = (Get-Command ninja.exe -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $ninja) { $ninja = Join-Path $vsCmake 'Ninja\ninja.exe' }
foreach ($tool in $cmake, $ninja) {
    if (-not (Test-Path -LiteralPath $tool)) { throw "找不到 $tool。請安裝 Visual Studio 的 C++ CMake 工具。" }
}
$dotnet = (Get-Command dotnet.exe -ErrorAction Stop | Select-Object -First 1).Source
$build = [IO.Path]::GetFullPath($BuildRoot)
$generator = @('-G','Ninja',"-DCMAKE_MAKE_PROGRAM=$ninja",'-DCMAKE_BUILD_TYPE=Release')

if (-not $OpenCvBuild) {
    $OpenCvBuild = Join-Path $build 'opencv'
    # shortcut: MSVC 14.52 的 /O2 會在目前 core 原始碼觸發 C1001，待較新版編譯器驗證後再恢復預設旗標。
    $opencvArgs = @(
        '-S', $repo, '-B', $OpenCvBuild
        # 避免 PATH 中的 MinGW cc 被當成組譯器，使 MSVC 建置誤判為 MINGW 並連結 pthread。
        '-DCMAKE_ASM_COMPILER=cl.exe'
        '-DCMAKE_CXX_FLAGS_RELEASE=/O1 /Ob1 /DNDEBUG'
        '-DBUILD_LIST=core,imgproc,imgcodecs,objdetect,calib,video'
        '-DBUILD_SHARED_LIBS=OFF', '-DBUILD_WITH_STATIC_CRT=ON'
        '-DBUILD_TESTS=OFF', '-DBUILD_PERF_TESTS=OFF', '-DBUILD_EXAMPLES=OFF'
        '-DBUILD_opencv_apps=OFF', '-DBUILD_JAVA=OFF', '-DBUILD_opencv_python3=OFF'
        '-DWITH_IPP=OFF', '-DWITH_ITT=OFF', '-DWITH_OPENCL=OFF'
        '-DWITH_FFMPEG=OFF', '-DWITH_MSMF=OFF', '-DWITH_DSHOW=OFF', '-DWITH_WIN32UI=OFF'
        '-DWITH_OPENEXR=OFF', '-DWITH_TIFF=OFF', '-DWITH_WEBP=OFF'
        '-DWITH_JASPER=OFF', '-DWITH_OPENJPEG=OFF', '-DWITH_AVIF=OFF', '-DWITH_GDAL=OFF'
        '-DWITH_LAPACK=OFF', '-DWITH_FREETYPE=OFF', '-DWITH_HARFBUZZ=OFF'
        '-DCPU_DISPATCH=', '-DBUILD_ZLIB=ON', '-DBUILD_JPEG=ON', '-DBUILD_PNG=ON'
    )
    Invoke-BuildStep $cmake ($opencvArgs + $generator)
    Invoke-BuildStep $cmake @('--build', $OpenCvBuild, '--parallel', "$Jobs")
}
$OpenCvBuild = (Resolve-Path -LiteralPath $OpenCvBuild).Path
if (-not (Test-Path -LiteralPath (Join-Path $OpenCvBuild 'OpenCVConfig.cmake'))) {
    throw "找不到 OpenCV 的 CMake 建置設定 $OpenCvBuild。"
}

$bridgeBuild = Join-Path $build 'bridge'
Invoke-BuildStep $cmake (@('-S', (Join-Path $PSScriptRoot 'native'), '-B', $bridgeBuild, "-DOpenCV_DIR=$OpenCvBuild") + $generator)
Invoke-BuildStep $cmake @('--build', $bridgeBuild, '--parallel', "$Jobs")
$bridge = Join-Path $bridgeBuild 'WorkbenchVision.dll'
if (-not (Test-Path -LiteralPath $bridge)) { throw "找不到原生橋接 DLL $bridge。" }

$stage = Join-Path ([IO.Path]::GetFullPath($OutputRoot)) (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
$publish = Join-Path $stage 'OpenCV-Vision-Workbench-CSharp'
New-Item -ItemType Directory -Path $publish | Out-Null
Invoke-BuildStep $dotnet @('publish', (Join-Path $PSScriptRoot 'VisionWorkbench.csproj'), '-c', 'Release',
    '-r', 'win-x64', '--self-contained', 'true', '-o', $publish, "-p:NativeBridgePath=$bridge", '--nologo')

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination (Join-Path $publish 'README.md')
$licenses = Join-Path $publish 'licenses'
New-Item -ItemType Directory -Path $licenses | Out-Null
$notices = @{
    'OpenCV.txt' = 'LICENSE'
    'libjpeg-turbo.md' = '3rdparty\libjpeg-turbo\LICENSE.md'
    'libpng.txt' = '3rdparty\libpng\LICENSE'
    'zlib.txt' = '3rdparty\zlib\README'
}
foreach ($notice in $notices.GetEnumerator()) {
    Copy-Item -LiteralPath (Join-Path $repo $notice.Value) -Destination (Join-Path $licenses $notice.Key)
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licenses\NetTopologySuite.md') -Destination $licenses

$report = Join-Path $stage 'verification.txt'
$runtime = Join-Path $publish 'OpenCV-Vision-Workbench-CSharp.exe'
$samples = Join-Path $repo 'samples\data'
$verifyArguments = @('--self-test', ('"{0}"' -f $report), ('"{0}"' -f $samples))
$check = Start-Process -FilePath $runtime -ArgumentList $verifyArguments -WindowStyle Hidden -Wait -PassThru
if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report | Out-Host }
if ($check.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $report)) { throw "工作台驗收失敗。結束碼 $($check.ExitCode)。" }

$zip = Join-Path $stage 'OpenCV-Vision-Workbench-CSharp-Windows-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($publish, $zip)
$zip
