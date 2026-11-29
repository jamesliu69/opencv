[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '.build/coverage'),
    [string]$OpenCvBuild = (Join-Path $PSScriptRoot '.build/opencv')
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$destination = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $destination -Force | Out-Null

# 跳過產物和未追蹤檔，只盤點版本控制下的公開 include 樹。
$headers = git -C $repo ls-files -- ':(glob)modules/*/include/**/*'
if ($LASTEXITCODE -ne 0 -or -not $headers) { throw '讀取 OpenCV 標頭清單失敗。' }
$moduleFiles = git -C $repo ls-files -- ':(glob)modules/*/CMakeLists.txt'
if ($LASTEXITCODE -ne 0 -or -not $moduleFiles) { throw '讀取 OpenCV 模組清單失敗。' }
$sampleFiles = git -C $repo ls-files -- 'samples' 'doc'
if ($LASTEXITCODE -ne 0 -or -not $sampleFiles) { throw '讀取 OpenCV 範例與文件清單失敗。' }

# 匯出定位線索供逐項複核。純 inline、未標記的模板及巨集仍須讀標頭。
$markers = 'CV_EXPORTS[A-Z_]*|CV_WRAP[A-Z_]*|CV_DEPRECATED[A-Z_]*|CVAPI[[:space:]]*\(|@defgroup|@addtogroup'
$declarations = git -C $repo grep -n -E $markers -- ':(glob)modules/*/include/**/*'
if ($LASTEXITCODE -ne 0 -or -not $declarations) { throw '讀取 OpenCV 宣告標記失敗。' }
$version = Select-String -LiteralPath (Join-Path $repo 'modules/core/include/opencv2/core/version.hpp') -Pattern '^#define CV_VERSION_(MAJOR|MINOR|REVISION|STATUS)' | ForEach-Object Line
$head = git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw '讀取工作樹 HEAD 失敗。' }
$upstream = git -C $repo log -1 --format=%H -- modules doc samples CMakeLists.txt
if ($LASTEXITCODE -ne 0) { throw '讀取 OpenCV 來源提交失敗。' }

$configuration = Join-Path $OpenCvBuild 'opencv2/opencv_modules.hpp'
$builtModules = if (Test-Path -LiteralPath $configuration) {
    Select-String -LiteralPath $configuration -Pattern '^#define HAVE_OPENCV_(\w+)' | ForEach-Object { $_.Matches[0].Groups[1].Value.ToLowerInvariant() }
} else {
    Write-Warning "找不到 $configuration，模組建置欄記為未知。"
}

$moduleFiles | ForEach-Object {
    $module = $_.Split('/')[1]
    [pscustomobject]@{
        Module = $module
        PublicHeaders = @($headers | Where-Object { $_.StartsWith("modules/$module/include/", [StringComparison]::Ordinal) }).Count
        Configured = if (-not $builtModules) { '未知' } elseif ($module -in $builtModules) { '是' } else { '否' }
        BuildFile = $_
    }
} | Export-Csv -LiteralPath (Join-Path $destination 'modules.csv') -NoTypeInformation -Encoding utf8BOM

$headers | Set-Content -LiteralPath (Join-Path $destination 'headers.txt') -Encoding utf8
$declarations | Set-Content -LiteralPath (Join-Path $destination 'declaration-markers.txt') -Encoding utf8
$sampleFiles | Set-Content -LiteralPath (Join-Path $destination 'samples-docs.txt') -Encoding utf8
@("HEAD=$head", "OpenCVSource=$upstream", $version) | Set-Content -LiteralPath (Join-Path $destination 'source.txt') -Encoding utf8
Write-Output "公開 include 檔案 $($headers.Count) 個，宣告及文件標記 $($declarations.Count) 行，範例及文件路徑 $($sampleFiles.Count) 筆。"
