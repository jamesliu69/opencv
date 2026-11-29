# OpenCV C# 工作台換機交接

更新日期為 2026-11-29（台北時間）。本分支收錄目前已整合的程式碼、驗收腳本、操作文件和能力矩陣。系統仍按批持續擴充，完整 OpenCV 功能覆蓋尚未達成。

## 在另一台電腦接續

```powershell
git clone --branch 5.x --single-branch https://github.com/jamesliu69/opencv.git opencv-workbench-csharp
Set-Location ./opencv-workbench-csharp/apps/vision-workbench-csharp
git status --short --branch
git log -5 --oneline
```

上面的 clone 取得 fork 的 `5.x`，不包含尚未發布的本機分支 `codex/contour-geometry-overlays`；換機前須另行保留該分支或經使用者指定發布目的地。在 Windows x64 使用 PowerShell 7、.NET 10 SDK 或可建置 .NET 10 的較新版 SDK，並安裝 MSVC x64/CMake 的 Visual Studio C++ 桌面工具。新電腦第一次建置請用 `./build-windows.ps1`，有同版本靜態庫快取時才加 `-OpenCvBuild ./.build/opencv`。建置會執行成品自測，通過後在 `dist` 產生免安裝 ZIP 和 `verification.txt`。桌面回歸需在互動 Windows 工作階段執行。

```powershell
./inventory-opencv.ps1
./build-windows.ps1
$zip = Get-ChildItem ./dist -Recurse -Filter OpenCV-Vision-Workbench-CSharp-Windows-x64.zip |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
./verify-processing-ui.ps1 -ZipPath $zip.FullName -CheckOpenCvEncoding -CheckOriginalPng -CheckBilevelPng -CheckThresholdMeasure -CheckResize -CheckAdvancedResize -CheckOrientation -CheckContours
```

## 交接點

- 個人 fork 的 `5.x` 包含原交接分支，以及後續的 HSV／HLS、XYZ、YCrCb 與三通道 YUV。此次合併暫停建置與測試。各批進度與實作細節見 [PROGRESS.md](PROGRESS.md)，API 覆蓋與待辦見 [OPEN_CV_COVERAGE.md](OPEN_CV_COVERAGE.md)。
- 「AOI 輪廓分析」可從檔案設定灰階門檻、擷取各層輪廓與 LinkRuns、檢視量測及匯出 PNG 疊圖和 CSV 頂點。C# 另支援標籤圖和偏移。無階層重載、有號 LinkRuns 及極端整數偏移均有成品回歸。
- 本機分支已將凸包、封閉簡化、最小旋轉框、輪廓矩及直線／橢圓擬合接入「AOI 輪廓分析」與 CSV；使用者可繪製擬合結果及輪廓質心。C# `ContourGeometry` 另提供開放簡化及凸包索引，`ContourFeatures` 提供完整矩、Hu 矩與擬合結果。使用者操作方式見 [README.md](README.md)；實測與產物見 [PROGRESS.md](PROGRESS.md)。
- 此機最新套件為 `dist/20261129-104611-301/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `C5E0B8994B5FBA0C476A1BB1123430045C0AE2964C6DC05DB2610933F611A852`；成品自測 30 項、輪廓專項及完整桌面回歸通過。完整證據及限制見 [PROGRESS.md](PROGRESS.md) 的批次 24。
- 合併色彩批次前的交接套件為 `dist/20261129-091103-471/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `CE5B7DBF5CB1B53921DFB14A205E9EA2D029DF6DA9239BCCFE8F9920372CDD52`。成品自測 **25 通過，0 失敗**。該交接套件的前一份套件通過 9 組完整桌面測試。[桌面報告](.build/evidence/processing-ui-20261129-090908-798/report.txt) 交接套件的兩次完整重跑分別等候「復原上一步」及「來源另存 PNG」控制項逾時。交接套件另通過乾淨啟動、基本影像處理與輪廓專項。[最新專項報告](.build/evidence/processing-ui-20261129-091229-023/report.txt)
- `dist`、`.build` 與驗收產物在原電腦本機生成。換機後依上述命令重建。

## 下一批

依 [OPEN_CV_COVERAGE.md](OPEN_CV_COVERAGE.md) 與使用者目標選擇下一批可離線功能。PROC-023 的 Lab／Luv 與線性 RGB 可獨立開發；輪廓功能尚未接入影像矩、浮點頂點與 3D 直線擬合。

## 工作規則

- 維持 C# WinForms、P/Invoke、自建 `WorkbenchVision.dll`，禁止使用 OpenCvSharp。影像來源優先用現有檔案與可重現合成樣本。硬體能力另記實機結果。
- 官方 `opencv/opencv` 上游唯讀。所有變更集中在工作台並保留於自己的本機分支或工作樹，不可合併或套用到追蹤上游的本機分支。使用者指定發布到自有 fork 時，先核對實際推送 URL 與目標儲存庫；禁止強推。依 [AI_POLICY.md](../../AI_POLICY.md) 遵守官方 GitHub 互動規則。
- 能力盤點對照 OpenCV 5.2.0-dev 的 `c685c9a222e3bd17ea374d4733f4139b4bd75bb4`。原本開發工作樹是 `D:/Github/opencv-workbench-csharp`。本次合併工作樹是 `D:/Github/opencv-workbench-fork-main`。換機後以個人 fork 的 `5.x` 為起點。
- 每批實作後實際建置、重跑自測及正常 UI 操作、更新紀錄並本機提交，然後接下一批。缺相機、模型或後端時，在矩陣記錄阻擋並接續其他可完成項。

## 建議技能

- `pstack:poteto-mode` 用於跨檔實作與整合。
- `code-comment-orchestrator` 用於變更範圍內可證實的繁體中文功能註解。
- `pstack:principle-sequence-verifiable-units` 與 `pstack:principle-prove-it-works` 用於切分及驗收。
- `git-worktree-expert` 用於獨立工作樹與安全合併。下次需要換機時更新 `handoff`。
