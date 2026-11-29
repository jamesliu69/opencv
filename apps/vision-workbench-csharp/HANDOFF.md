# OpenCV C# 工作台換機交接

更新日期為 2026-11-29（台北時間）。本分支收錄目前已整合的程式碼、驗收腳本、操作文件和能力矩陣。系統仍按批持續擴充，完整 OpenCV 功能覆蓋尚未達成。

## 在另一台電腦接續

```powershell
git clone --branch codex/vision-workbench-csharp-handoff --single-branch https://github.com/jamesliu69/opencv.git opencv-workbench-csharp
Set-Location ./opencv-workbench-csharp/apps/vision-workbench-csharp
git status --short --branch
git log -5 --oneline
```

在 Windows x64 使用 PowerShell 7、.NET 10 SDK 和已安裝 MSVC x64/CMake 的 Visual Studio C++ 桌面工具。新電腦第一次建置請用 `./build-windows.ps1`，有同版本靜態庫快取時才加 `-OpenCvBuild ./.build/opencv`。建置會執行成品自測，通過後在 `dist` 產生免安裝 ZIP 和 `verification.txt`。桌面回歸需在互動 Windows 工作階段執行。

```powershell
./inventory-opencv.ps1
./build-windows.ps1
$zip = Get-ChildItem ./dist -Recurse -Filter OpenCV-Vision-Workbench-CSharp-Windows-x64.zip |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
./verify-processing-ui.ps1 -ZipPath $zip.FullName -CheckOpenCvEncoding -CheckOriginalPng -CheckBilevelPng -CheckThresholdMeasure -CheckResize -CheckAdvancedResize -CheckOrientation -CheckContours
```

## 交接點

- 程式碼整合點為 `a3ec2ceaf0e3301df2f50c77174fbc49ae3cbf15`，已包含批次 17 的 BGR565／BGR555。各批進度與實作細節見 [PROGRESS.md](PROGRESS.md)，API 覆蓋與待辦見 [OPEN_CV_COVERAGE.md](OPEN_CV_COVERAGE.md)。
- 「AOI 輪廓分析」可從檔案設定灰階門檻、擷取各層輪廓與 LinkRuns、檢視量測及匯出 PNG 疊圖和 CSV 頂點。C# 另支援標籤圖和偏移。無階層重載、有號 LinkRuns 及極端整數偏移均有成品回歸。
- 原生幾何已接入 `ContourGeometry`，包含開放／封閉簡化、凸包頂點與索引、最小旋轉框及四角。此組新運算目前可從 C# 呼叫。既有「幾何圖形運算」仍可操作向量量測與布林運算。使用者操作方式見 [README.md](README.md)。
- 本機最終套件為 `dist/20261129-091103-471/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `CE5B7DBF5CB1B53921DFB14A205E9EA2D029DF6DA9239BCCFE8F9920372CDD52`。成品自測 **25 通過，0 失敗**。前一份整合套件通過 9 組完整桌面測試。[桌面報告](.build/evidence/processing-ui-20261129-090908-798/report.txt) 最終套件的兩次完整重跑分別等候「復原上一步」及「來源另存 PNG」控制項逾時。 最終套件另通過乾淨啟動、基本影像處理與輪廓專項。[最新專項報告](.build/evidence/processing-ui-20261129-091229-023/report.txt)
- `dist`、`.build` 與驗收產物在原電腦本機生成。換機後依上述命令重建。

## 接手後第一批

1. 在「AOI 輪廓分析」用既有的 `ContourResult.Points` 接入三個幾何疊繪選項（凸包、指定 epsilon 的封閉簡化、最小旋轉框）。維持原始輪廓與面積欄位的語意，新增衍生頂點的 CSV 欄位或記錄，沿用現有來源覆寫保護。
2. 用既有凹多邊形、已知旋轉框、單點及共線點驗收，再從乾淨 ZIP 操作 WinForms、匯出 PNG 與 CSV 並核對實際頂點及檔案。通過後更新矩陣及進度並本機提交。
3. 接續輪廓矩、直線及橢圓擬合，並依矩陣補其餘可離線功能。PROC-021 的 HSV／HLS 含 `_FULL` 仍可獨立開發。

## 工作規則

- 維持 C# WinForms、P/Invoke、自建 `WorkbenchVision.dll`，禁止使用 OpenCvSharp。影像來源優先用現有檔案與可重現合成樣本。硬體能力另記實機結果。
- 官方 `opencv/opencv` 上游唯讀。所有變更集中在工作台。使用者自有 fork 是 `jamesliu69/opencv`，換機分支是 `codex/vision-workbench-csharp-handoff`。各倉庫的預設 `5.x` 都要保持唯讀，禁止強推。依 [AI_POLICY.md](../../AI_POLICY.md) 遵守官方 GitHub 互動規則。
- 能力盤點對照 OpenCV 5.2.0-dev 的 `c685c9a222e3bd17ea374d4733f4139b4bd75bb4`。原本開發工作樹是 `D:/Github/opencv-workbench-csharp`。本次交接工作樹是 `D:/Github/opencv-workbench-contours-integrated`。換機後以 fork 的交接分支為起點。
- 每批實作後實際建置、重跑自測及正常 UI 操作、更新紀錄並本機提交，然後接下一批。缺相機、模型或後端時，在矩陣記錄阻擋並接續其他可完成項。

## 建議技能

- `pstack:poteto-mode` 用於跨檔實作與整合。
- `code-comment-orchestrator` 用於變更範圍內可證實的繁體中文功能註解。
- `pstack:principle-sequence-verifiable-units` 與 `pstack:principle-prove-it-works` 用於切分及驗收。
- `git-worktree-expert` 用於獨立工作樹與安全合併。下次需要換機時更新 `handoff`。
