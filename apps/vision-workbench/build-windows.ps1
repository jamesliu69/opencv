# 使用目前 Python x64 環境建置免安裝資料夾與 ZIP。
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'),
    [string]$Python = 'python'
)

$ErrorActionPreference = 'Stop'
$name = 'OpenCV-Vision-Workbench'
$runId = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$root = Join-Path ([System.IO.Path]::GetFullPath($OutputDirectory)) $runId
$folder = Join-Path $root $name
$archive = Join-Path $root "$name-Windows-x64.zip"
if (Test-Path -LiteralPath $root) {
    throw "建置輸出目錄已存在：$root"
}
New-Item -Path $root -ItemType Directory | Out-Null
$buildArgs = @('-m', 'PyInstaller', '--onedir', '--windowed', '--name', $name,
    '--distpath', $root, '--workpath', (Join-Path $root 'work'),
    '--specpath', $root, '--collect-data', 'cv2', '--copy-metadata', 'Pillow')

# Tcl/Tk 9 可將指令庫嵌入 DLL 的 zipfs，PyInstaller 無法用一般檔案路徑收集。
$extractTk = @"
from pathlib import Path
import platform
import struct
import sys
import tkinter as tk

if (sys.platform != 'win32' or struct.calcsize('P') != 8
        or platform.machine().upper() not in ('AMD64', 'X86_64')):
    raise SystemExit('The build requires Windows x64 Python.')
root = tk.Tk()
root.withdraw()
try:
    for variable, dest in [('tcl_library', '_tcl_data'), ('tk_library', '_tk_data')]:
        source = str(root.tk.getvar(variable))
        if source.startswith('//zipfs:'):
            target = Path(sys.argv[1]) / dest
            root.tk.call('file', 'copy', source, target.as_posix())
            print(f'{target};{dest}')
finally:
    root.destroy()
"@
$tkData = & $Python -c $extractTk $root
if ($LASTEXITCODE -ne 0) {
    throw "無法取得 Tcl/Tk 資源，退出碼 $LASTEXITCODE"
}
foreach ($data in $tkData) {
    $buildArgs += @('--add-data', $data)
}
$buildArgs += Join-Path $PSScriptRoot 'app.py'
& $Python @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "PyInstaller 失敗，退出碼 $LASTEXITCODE"
}

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $folder
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\..\LICENSE') -Destination $folder
$pythonHome = & $Python -c 'import sys; print(sys.base_prefix)'
if ($LASTEXITCODE -ne 0) {
    throw "無法取得 Python 執行環境路徑，退出碼 $LASTEXITCODE"
}
$pythonLicense = Join-Path $pythonHome 'LICENSE.txt'
if (Test-Path -LiteralPath $pythonLicense -PathType Leaf) {
    Copy-Item -LiteralPath $pythonLicense -Destination (Join-Path $folder 'Python-LICENSE.txt')
}
Compress-Archive -LiteralPath $folder -DestinationPath $archive
Write-Output $archive
