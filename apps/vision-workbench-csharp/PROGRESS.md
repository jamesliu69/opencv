# C# OpenCV 工作台進度

工作樹為 `D:\Github\opencv-workbench-csharp`，分支為 `codex/vision-workbench-csharp`。v2 基線是 `9ad5df34b8766edea41d95119c58999d7fc50ef1`。OpenCV 來源提交及逐項狀態見 [OPEN_CV_COVERAGE.md](OPEN_CV_COVERAGE.md)。

從本目錄執行 `git log -1 --format='%h %s' -- .` 可讀出最新工作台提交。批次 01 提交為 `7c09c0a0edd90ed9442b45a799200951cc9badf0`，批次 02 為 `950f93c154dce27d334d578742a7d286fba3c0b1`，批次 03 為 `654537f87a8c3accdf3cfc1ac73a322e98726d91`。批次 04 提交主旨為 `feat(vision-workbench): 保留來源 PNG 的原始位元深度與 alpha`。

## 批次 01　門檻與形態學

- **基線**　以 `./build-windows.ps1` 從指定 checkout 建置靜態 OpenCV、橋接、WinForms 及自含套件。v2 的八項既有驗收全部通過。[基線驗收](dist/20261129-073008-119/verification.txt)
- **盤點**　十個實際編入的模組、十二個其他模組目錄及 291 個公開 include 追蹤檔案。首次矩陣共 47 列，含 12 列已離線驗證、4 列已實作待驗證、11 列待實作、17 列待盤點、1 列待實機驗證及 2 列平台不適用。待盤點列仍含能力家族。
- **Release 與離線驗收**　九項成品自測全部通過。新增測試涵蓋固定／Otsu／Triangle 各五種模式、四種自適應組合、28 種形態學及結構元素組合、精確像素與尺寸、歷程復原、舊橋接預設及不合法輸入。[Release 驗收](dist/20261129-074254-057/verification.txt)
- **桌面驗收**　另從乾淨目錄解壓 ZIP 並以正常入口啟動。透過 WinForms 開檔對話框載入 9 × 9 PNG，操作 Triangle 反向二值與復原，再操作菱形梯度並另存。逐一讀回全部 81 個像素，來源雜湊相同。[桌面報告](.build/evidence/processing-ui-20261129-074258-271/report.txt) [匯出 PNG](.build/evidence/processing-ui-20261129-074258-271/形態學梯度結果.png)
- **免安裝包**　`dist/20261129-074254-057/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `18252F544C686674F082BC09B122A7E0CEB2343E73E0AF6FB57D9C4B16E8C21C`。這是本批離線產物。
- **實機**　本批使用合成影像與儲存庫內的既有棋盤樣本。

## 批次 02　OpenCV 單張影像編碼

- **入口**　在影像處理頁使用「OpenCV 編碼另存」，可選 PNG 壓縮 0～9、JPEG 品質 0～100 及漸進式 JPEG。沿用原子寫入與來源保護。「另存結果」及 AOI 匯出仍採既有的呼叫。
- **Release 與離線驗收**　十項成品自測通過。PNG 逐像素相符，JPEG 輸出尺寸與色塊容差相符。用固定圖比較壓縮級別、JPEG 品質端點及基線／漸進標記。錯誤設定及來源覆寫被拒絕。補上矩形核心膨脹兩次的像素回歸。[Release 驗收](dist/20261129-075158-364/verification.txt)
- **桌面驗收**　從同一 ZIP 乾淨解壓，正常開檔。先取消一次編碼，核對未建立檔案，再用 UI 匯出壓縮 9 的 PNG 和品質 88 的漸進 JPEG。讀回 81 個 PNG 像素，並核對 zlib 壓縮提示、JPEG 尺寸、像素、量化表與漸進標記。[桌面報告](.build/evidence/processing-ui-20261129-075202-579/report.txt)
- **免安裝包**　`dist/20261129-075158-364/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `9035BF75E84DDF5955FCFA0B65829EF928B0CAF52ED3483992A7F083AFF2338F`。
- **盤點**　矩陣 48 列，含 13 列已離線驗證、4 列已實作待驗證、10 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。能力家族仍待細分。

## 批次 03　原始像素型別與單張讀取旗標

- **入口**　從工作台 C# 呼叫 `NativeVision.DecodeRaw`，再使用 `NativeImage.Layout` 及 `CopySamples`。README 有呼叫範例。現有 WinForms 預覽仍用原本的 8 位元灰階及 BGR 入口。
- **離線驗收**　十一項成品自測通過。16 位元 PNG 的 64 個原始樣本逐值吻合，含 alpha PNG 的 BGRA、BGR、RGB 各自有色序斷言。另驗證 16UC3、縮減尺寸、JPEG EXIF 方向、衝突旗標、損壞資料及容量不足時不改動目的陣列。[Release 驗收](dist/20261129-075715-535/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓並啟動，既有開檔、處理、預覽、復原、取消與 PNG／JPEG 另存通過。新增的原始讀取證據來自實際 C# 和 DLL 的離線自測。[桌面報告](.build/evidence/processing-ui-20261129-075719-452/report.txt)
- **免安裝包**　`dist/20261129-075715-535/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `A3B660A21404A81C06D03347BE7F310A17D0AB410AD66AE496E444ACBDB9EDBB`。
- **盤點**　矩陣 50 列，含 15 列已離線驗證、4 列已實作待驗證、10 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 04　來源另存 PNG

- **基線**　舊編碼橋接拒絕以 `IMREAD_UNCHANGED` 成功讀入的 16UC1 及 8UC4。[橋接基線](.build/evidence/native-read-fixtures/encode-before.txt)
- **入口**　「影像處理」→「來源另存 PNG」另外選來源及輸出，再設定壓縮級別。解析來源時使用 `IMREAD_UNCHANGED`，由原子輸出保護來源與處理頁已開啟的檔案。C# 可直接傳入 `NativeImage`。輸出保留像素與 alpha，原檔中繼資料的處理見 IO-005。
- **Release 與離線驗收**　12 項成品自測通過。灰階、BGR、BGRA 各以 8U／16U 及壓縮 0／9 往返逐樣本吻合。驗證 16 位元透明像素的原始色彩、Unicode、錯誤色序、32F、JPEG 拒絕 alpha 及來源保護。壞檔失敗時保留既有輸出且未留下暫存檔。[Release 驗收](dist/20261129-080324-074/verification.txt)
- **桌面驗收**　同一 ZIP 乾淨解壓並開啟八分頁程式。用「來源另存 PNG」先取消，再匯出 Gray16 和 Bgra32。由 WIC 讀回精確尺寸、像素格式與所有已知樣本。兩張來源雜湊未變，先前處理的菱形梯度再另存後仍有相同的 81 個像素。[桌面報告](.build/evidence/processing-ui-20261129-080449-254/report.txt)
- **免安裝包**　`dist/20261129-080324-074/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `2642B3F7CAD6420143485BB77EA8DA4E02F12EAA2D1AA53E8830791923EE8B4D`。
- **盤點**　矩陣 51 列，含 16 列已離線驗證、4 列已實作待驗證、10 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 重跑

```powershell
./inventory-opencv.ps1
./build-windows.ps1 -OpenCvBuild ./.build/opencv
$zip = Get-ChildItem ./dist -Recurse -Filter OpenCV-Vision-Workbench-CSharp-Windows-x64.zip |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
./verify-processing-ui.ps1 -ZipPath $zip.FullName -CheckOpenCvEncoding -CheckOriginalPng
```

沒有靜態庫快取時執行 `./build-windows.ps1`。桌面驗收需同一個 Windows 使用者工作階段。相同成品自測可重跑，不需遠端存取、相機或其他設備。`dist` 及 `.build` 內的驗收檔是產物，每個 checkout 以本節命令重新生成。

## 下一批　PNG 進階編碼旗標

- 已以同一 OpenCV 靜態庫直接呼叫 `imencode`。33 × 16 黑白樣本能輸出 1 位元 PNG，讀回每樣本相符。七種濾波旗標、五種壓縮策略都可產生 PNG，6 位元組 zlib 緩衝實際形成七個 IDAT 區塊。對照輸出、原生探針及 CMake 來源在 `.build/evidence/png-options`。[對照報告](.build/evidence/png-options/probe.txt)
- 第一個實作步驟是從 IO-006 細分上述旗標，接到同一原生編碼流程並留下預設輸出的回歸驗證。指定壓縮級別會重設策略，參數順序須符合 `grfmt_png.cpp` 的實作。1 位元輸出須限制為已知黑白的 8 位元灰階樣本，避免捨棄其他值。
- 待細分項包含未接的多深度、alpha、遮罩及門檻數值、非中心的形態學核心、各媒體後端、模型與硬體依賴。完整待辦以覆蓋矩陣為準。
