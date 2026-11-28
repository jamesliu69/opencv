# C# OpenCV 工作台進度

工作樹為 `D:\Github\opencv-workbench-csharp`，分支為 `codex/vision-workbench-csharp`。v2 基線是 `9ad5df34b8766edea41d95119c58999d7fc50ef1`。OpenCV 來源提交及逐項狀態見 [OPEN_CV_COVERAGE.md](OPEN_CV_COVERAGE.md)。

從本目錄執行 `git log -1 --format='%h %s' -- .` 可讀出最新工作台提交。完成首批的提交主旨為 `feat(vision-workbench): 擴充門檻與形態學並建立 OpenCV 覆蓋矩陣`。

## 批次 01　門檻與形態學

- **基線**　以 `./build-windows.ps1` 從指定 checkout 建置靜態 OpenCV、橋接、WinForms 及自含套件。v2 的八項既有驗收全部通過。[基線驗收](dist/20261129-073008-119/verification.txt)
- **盤點**　十個實際編入的模組、十二個其他模組目錄及 291 個公開 include 追蹤檔案。首次矩陣共 47 列，含 12 列已離線驗證、4 列已實作待驗證、11 列待實作、17 列待盤點、1 列待實機驗證及 2 列平台不適用。待盤點列仍含能力家族。
- **Release 與離線驗收**　九項成品自測全部通過。新增測試涵蓋固定／Otsu／Triangle 各五種模式、四種自適應組合、28 種形態學及結構元素組合、精確像素與尺寸、歷程復原、舊橋接預設及不合法輸入。[Release 驗收](dist/20261129-074254-057/verification.txt)
- **桌面驗收**　另從乾淨目錄解壓 ZIP 並以正常入口啟動。透過 WinForms 開檔對話框載入 9 × 9 PNG，操作 Triangle 反向二值與復原，再操作菱形梯度並另存。逐一讀回全部 81 個像素，來源雜湊相同。[桌面報告](.build/evidence/processing-ui-20261129-074258-271/report.txt) [匯出 PNG](.build/evidence/processing-ui-20261129-074258-271/形態學梯度結果.png)
- **免安裝包**　`dist/20261129-074254-057/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `18252F544C686674F082BC09B122A7E0CEB2343E73E0AF6FB57D9C4B16E8C21C`。這是本批離線產物。
- **實機**　本批使用合成影像與儲存庫內的既有棋盤樣本。

## 重跑

```powershell
./inventory-opencv.ps1
./build-windows.ps1 -OpenCvBuild ./.build/opencv
$zip = Get-ChildItem ./dist -Recurse -Filter OpenCV-Vision-Workbench-CSharp-Windows-x64.zip |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
./verify-processing-ui.ps1 -ZipPath $zip.FullName
```

沒有靜態庫快取時執行 `./build-windows.ps1`。桌面驗收需同一個 Windows 使用者工作階段。相同成品自測可重跑，不需遠端存取、相機或其他設備。

## 下一批　OpenCV 單張影像編碼

- 先接 `imencode` 的 8U PNG／JPEG，沿用現有影像處理頁、Unicode 路徑與 `OutputFile.Write` 的來源保護。既有 AOI 配方及報表沿用原來的儲存呼叫。
- 第一個可直接執行的步驟是新增程式化匯出驗收。以固定像素 PNG、可容差的 JPEG、錯誤設定以及拒絕覆寫來源為樣本，從測試追到 `WorkbenchVision.dll`。以既有編碼流程作為輸出相容性基線。
- 待細分項包含未接的多深度、alpha、遮罩及門檻數值、非中心的形態學核心、各媒體後端、模型與硬體依賴。完整待辦以覆蓋矩陣為準。
