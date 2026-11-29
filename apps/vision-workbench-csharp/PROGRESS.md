# C# OpenCV 工作台進度

目前工作樹為 `D:\Repo\opencv`，本批分支為 `codex/contour-geometry-overlays`。v2 基線是 `9ad5df34b8766edea41d95119c58999d7fc50ef1`。OpenCV 來源提交及逐項狀態見 [OPEN_CV_COVERAGE.md](OPEN_CV_COVERAGE.md)。

從本目錄執行 `git log -1 --format='%h %s' -- .` 可讀出最新工作台提交。批次 01 至 06 分別為 `7c09c0a0ed`、`950f93c154`、`654537f87a`、`30f7cf8396`、`44182f65d9`、`6438799f47`。批次 05 的驗收補強為 `5d37962001`，批次 06 的遮罩修正為 `da04e4aa90`。批次 07 為 `cbece392de`，批次 08 為 `6a0f88d2bb`，批次 09 為 `1fded291ce`，批次 10 為 `b514abd7b3`，批次 11 為 `e88407ea32`，批次 12 為 `596efa93bf`，批次 13 為 `49b5db02ad`，批次 14 為 `1f817a0a1f`，批次 15 為 `165df5eebf`。盤點重跑修正為 `062586aa5f`，批次 16 為 `d356f7928b`，批次 17 為 `3c2a6dbca6`。批次 18 提交主旨為 `feat(vision-workbench): 接入 HSV 與 HLS 色彩空間`。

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

## 批次 05　單張 PNG 進階編碼旗標

- **基線**　同一 OpenCV 靜態庫直接呼叫 `imencode`。33 × 16 黑白樣本輸出 1 位元 PNG，逐樣本相符。七種濾波值、五種壓縮策略皆輸出 PNG，6 位元組緩衝形成七個 IDAT 區塊。原生探針及 CMake 來源在 `.build/evidence/png-options`。[對照報告](.build/evidence/png-options/probe.txt)
- **入口**　C# `NativeVision.EncodePng` 的 `PngEncodingOptions` 支援壓縮、策略、濾波、zlib 緩衝及 1 位元。可選值留空採用 OpenCV 預設。「來源另存 PNG」提供 1 位元黑白勾選，來源須為 8 位元灰階且每個像素為 0 或 255。
- **Release 與離線驗收**　13 項成品自測通過。檢查全部濾波值和逐列類型、五種策略與固定 Huffman 碼、IDAT 兩端、黑白標頭、逐樣本、參數及輸入拒絕。明確指定相同壓縮級別時，新舊入口輸出的 PNG 位元組一致。審查後改用 129 × 129 樣本驗證緩衝上限，預設 8 KiB 會分塊，1 MiB 則寫出單個超過 8 KiB 的 IDAT。[Release 驗收](dist/20261129-081221-916/verification.txt)
- **桌面驗收**　ZIP 乾淨解壓後，從影像處理的來源匯出對話框勾選 1 位元黑白。標頭是 1 位元灰階，GDI+ 讀回 9 × 2 的全部 18 個像素，來源雜湊一致。同次跑完 Gray16、BGRA、取消、JPEG 及既有桌面流程。[桌面報告](.build/evidence/processing-ui-20261129-081226-030/report.txt)
- **免安裝包**　`dist/20261129-081221-916/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `5151DEAFADF2DED40B1F0004C0DD3C41E0B2D135C3233DFAF0188DCA9EC9DC08`。
- **盤點**　矩陣 52 列，含 17 列已離線驗證、4 列已實作待驗證、10 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 06　多深度門檻、遮罩與只量測

- **基線**　同一 OpenCV 靜態庫的已知答案為 8U 遮罩 Otsu 回傳 20、16U Otsu 回傳 1,000、32FC2 固定門檻回傳 0.5。探針也顯示 8U 的不可表示門檻經底層整數轉換後與輸入差異很大，橋接因此檢查數值範圍。原生探針及建置來源在 `.build/evidence/threshold-options`。[對照報告](.build/evidence/threshold-options/probe.txt)
- **入口**　C# `NativeImage.FromSamples` 可直接建立七種原生深度的二維矩陣。用 `NativeVision.ThresholdRaw` 取得實際門檻與同型像素，可選同尺寸 8UC1 遮罩及 `dryRun`。遮罩外保留來源像素，呼叫端可選只量測數值。
- **遮罩邊界修正**　OpenCV 整數門檻捷徑可能將遮罩外樣本一同填寫。成品 DLL 重現 8U 遮罩外的 20 被改為 0，橋接補回遮罩外來源值後，原樣本與上下門檻重試均相符。回歸涵蓋 8U、16U、16S 及全零遮罩。[修正前](.build/evidence/threshold-options/masked-boundary-before.txt) [修正後](.build/evidence/threshold-options/masked-boundary-after.txt)
- **Release 與離線驗收**　14 項成品自測通過。逐樣本核對五種固定模式、負數門檻、16U 遮罩 Otsu、浮點多通道、Triangle 遇均勻零值的門檻 1、全零遮罩、只量測、來源獨立性及錯誤尺寸／深度／數值。[Release 驗收](dist/20261129-081809-199/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓啟動。既有開啟、反向 Triangle、復原、形態學與各種 PNG／JPEG 匯出皆通過。新增的多深度及遮罩門檻由 C# 成品自測驗證。下一批接桌面門檻數值。[桌面報告](.build/evidence/processing-ui-20261129-081813-585/report.txt)
- **免安裝包**　`dist/20261129-081809-199/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `D1AF91FEF2400431DD8349AE7EED07A019F135581472CBB11F959B4F926D5C57`。
- **盤點**　矩陣 54 列，含 19 列已離線驗證、4 列已實作待驗證、10 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 07　桌面門檻數值與只量測

- **基線**　成品 DLL 對 9 × 9 單亮點樣本，固定門檻回傳 127、Otsu 回傳 0、Triangle 回傳 2，只量測時回傳影像指標為空。[桌面樣本對照](.build/evidence/threshold-options/desktop-fixture.txt)
- **入口**　影像處理頁選擇固定、Otsu 或 Triangle 後，可按「只量測門檻」。狀態欄顯示數值。正常套用同樣回傳本次使用的數值，自適應門檻仍由各區域分別計算。
- **Release 與離線驗收**　14 項自測通過。處理文件核對三種全圖門檻、五種套用模式、數值與原像素，並以同一物件與步數檢查只量測保留直方圖及復原歷程。[Release 驗收](dist/20261129-082149-023/verification.txt)
- **桌面驗收**　成品 ZIP 乾淨解壓後實際點選三種只量測，讀取數值 127、0、2。確認自適應門檻不啟用量測按鈕、復原維持原狀、量測後另存的 81 個原像素吻合，且套用 Triangle 顯示門檻 2。舊桌面路徑全數通過。[桌面報告](.build/evidence/processing-ui-20261129-082153-282/report.txt)
- **免安裝包**　`dist/20261129-082149-023/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `239F6EEB8426CB88D7C1060B16AEE6A31E954EDAF32B779A4BDAC1E1E9879282`。
- **盤點**　矩陣 55 列，含 20 列已離線驗證、4 列已實作待驗證、10 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 08　遮罩門檻的自訂目的初值

- **入口**　C# 呼叫 NativeVision.ThresholdRaw 時傳入遮罩和同尺寸、同型別、同通道順序的 initialDestination。遮罩外複製初值，來源與初值保持原樣。只量測時只回傳門檻。
- **原生驗收**　直接載入成品 WorkbenchVision.dll，舊匯出以門檻 10 回傳 [0,10,199,255]。新匯出回傳 [0,42,199,44]，門檻上界 255 回傳 [0,42,0,44]。逐樣本確認來源與初值未變。[原生匯出報告](.build/evidence/threshold-seeded/bridge.txt) [OpenCV 對照](.build/evidence/threshold-seeded/probe.txt)
- **Release 與離線驗收**　14 項成品自測通過。加測門檻上下界、全零遮罩、只量測、空遮罩、尺寸／型別／色序不合，以及非空影像處理歷程量測後仍可復原。[Release 驗收](dist/20261129-082426-211/verification.txt)
- **桌面回歸**　同一 ZIP 由乾淨目錄啟動，五組桌面驗收均通過。本批新增的目的初值由 C# 入口與原生匯出驗收。[桌面報告](.build/evidence/processing-ui-20261129-082430-428/report.txt)
- **免安裝包**　dist/20261129-082426-211/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip，SHA-256 為 93D8E7EEC79C6F8931DDAE3E75BEBD93CF697DDEBD590D61A7753307D339D734。
- **盤點**　矩陣 55 列，含 21 列已離線驗證、4 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 09　自訂核心與多深度形態學

- **OpenCV 對照**　同一靜態庫驗證非中心錨點、帶負值的 hit-or-miss 核心和 32F 常數邊界。[原生探針](.build/evidence/morphology-options/probe.txt)
- **入口**　從 C# 呼叫 `NativeVision.MorphologyRaw`，用自訂核心、錨點、重複次數和邊界。回傳矩陣保留來源尺寸、深度及通道順序。
- **Release 與離線驗收**　15 項成品自測通過。自訂形態學逐樣本比對八種操作、四種邊界、非中心錨點、偶數和稀疏核心、重複次數、五種深度及 16 位元四通道常數。另核對二值圖樣、無效遮罩圖樣、非法參數及來源和核心樣本。[Release 驗收](dist/20261129-082910-543/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓啟動後五組桌面驗收通過，包含逐像素讀回桌面菱形梯度 PNG。本批新增自訂核心由 C# 成品入口驗收。[桌面報告](.build/evidence/processing-ui-20261129-082922-956/report.txt)
- **免安裝包**　`dist/20261129-082910-543/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `9793E48BC240444638465DA19B95A124F552E847FB0C6130E744C948D57BC6B5`。
- **盤點**　矩陣 57 列，含 22 列已離線驗證、4 列已實作待驗證、10 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 10　結構元素及空核心形態學

- **OpenCV 對照**　同一靜態庫實測 4 × 2 十字的置中與自訂核心。空核心傳入錨點 (0,0)，直接膨脹以置中計算，`morphologyEx` 則使用該錨點。[原生探針](.build/evidence/morphology-kernels/probe.txt)
- **入口**　`CreateMorphologyKernel` 產生四種 8UC1 核心。`ErodeRaw`、`DilateRaw` 與 `MorphologyRaw` 可省略核心。各入口沿用對應的 OpenCV 空核心行為。
- **邊界**　橋接檢查對齊列寬及原生 CPU 濾波器的環形緩衝區偏移，提前拒絕超過整數範圍的核心、來源及重複次數組合。此判斷由上述 OpenCV checkout 的整數算式核對。自測使用可立即拒絕的參數。
- **Release 與離線驗收**　16 項成品自測通過。逐格核對四種結構元素，涵蓋矩形尺寸、偶數邊長、非中心十字、單格，以及兩類原生入口的空核心輸出和拒絕條件。[Release 驗收](dist/20261129-083502-214/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓，五組桌面驗收通過。本批新增的程式化入口另由成品自測驗收。[桌面報告](.build/evidence/processing-ui-20261129-083511-341/report.txt)
- **免安裝包**　`dist/20261129-083502-214/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `FD84A4079489065FDEBE65FB69EA3544C0483A334427C84826660BBB1850A7A2`。
- **盤點**　矩陣 57 列，含 23 列已離線驗證、4 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 11　OpenCV 5 布林樣本及形態學

- **OpenCV 對照**　同一靜態庫逐項跑八種形態學。侵蝕、膨脹、開、閉回傳布林型別；梯度、頂帽、黑帽與 hit-or-miss 拒絕該來源。[原生探針](.build/evidence/morphology-bool/probe.txt)
- **入口**　`NativeImage.FromSamples` 可用 `ImageDepth.Boolean` 建立二維布林影像。每樣本使用單一位元組 0 或 1，通道交錯。四種可用的形態學回傳同型矩陣。
- **Release 與離線驗收**　17 項成品自測通過。逐樣本驗證四種運算、直接膨脹與侵蝕、常數邊界及三通道。非法布林值、樣本個數不符與其餘形態學模式由橋接拒絕。[Release 驗收](dist/20261129-083643-547/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓後，五組桌面驗收通過。此批新增的布林樣本與運算使用 C# 入口。[桌面報告](.build/evidence/processing-ui-20261129-083653-106/report.txt)
- **免安裝包**　`dist/20261129-083643-547/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `7A0EBDD335CD03DED45646565FD29D48435437BB5CB4C984E5A5B9763231BBE8`。
- **盤點**　矩陣 58 列，含 24 列已離線驗證、4 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 12　原生矩陣像素深度

- **OpenCV 對照**　從此 checkout 的公開標頭盤點 0～14 共 15 種深度。同一靜態庫逐一建立、複製和讀回三通道矩陣，保留所有原始位元。[原生探針](.build/evidence/matrix-depths/probe.txt)
- **入口**　`NativeImage.FromSamples` 增加 FP16、BF16、64U、64S、32U 與兩種 FP8。以 `Layout` 讀取原生深度，`CopySamples` 讀回交錯位元組。各運算依各自支援的型別驗收。
- **Release 與離線驗收**　18 項成品自測通過。15 種型別均以兩列三通道逐位元組複查，包含 FP16／BF16 的負零與 NaN、128 通道、過長與過短緩衝區、保留深度代碼及清空輸入陣列後的資料獨立性。[Release 驗收](dist/20261129-083930-974/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓啟動，五組桌面驗收通過。[桌面報告](.build/evidence/processing-ui-20261129-083942-398/report.txt)
- **免安裝包**　`dist/20261129-083930-974/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `781F81CEAE780ED68483280C3E6D9F3F95A4D58100BE0C53A81BA3DF450BB790`。
- **盤點**　矩陣 58 列，含 25 列已離線驗證、4 列已實作待驗證、8 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 13　縮放比例與七種插值

- **OpenCV 對照**　同一靜態庫回傳七種插值的 4 × 1 全像素。線性指定尺寸為 [0,38,83,120]，X 比例 1.4 為 [0,34,77,120]，兩種結果尺寸相同。32F 的精確線性採線性運算。[原生探針](.build/evidence/raw-resize/probe.txt)
- **入口**　C# `ResizeRaw` 可指定尺寸或比例與插值，結果保留原生型別與通道。桌面「指定尺寸縮放」沿用原有自動選擇。
- **Release 與離線驗收**　19 項成品自測通過。核對七種插值、比例和尺寸的像素差異、32F 線性轉用、64UC2 最近鄰及精確最近鄰、錯誤參數、來源及桌面文件的雙軸與單軸預設。[Release 驗收](dist/20261129-084328-561/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓後，六組桌面驗收通過。由「指定尺寸縮放」將 9 × 9 單亮點匯出為 3 × 3 PNG，中央為 28、其餘為 0。復原後執行原有桌面驗收。[桌面報告](.build/evidence/processing-ui-20261129-084338-783/report.txt)
- **免安裝包**　`dist/20261129-084328-561/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `4619FF705EBF5657E6F504595019B8971D0947E07B4E88D3B171EA77FE50BEB8`。
- **盤點**　矩陣 59 列，含 26 列已離線驗證、3 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 14　桌面插值及倍率縮放

- **入口**　在「影像處理」的「幾何」使用「自訂插值縮放」指定寬高，或用「依比例縮放」指定兩軸倍率。兩者均可選七種插值，沿用既有處理、另存和復原流程。
- **Release 與離線驗收**　20 項成品自測通過。驗證新增操作編號維持原有順序、兩個新操作的像素、無效倍率或插值、失敗保留目前影像與歷程，以及復原。[Release 驗收](dist/20261129-084637-117/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓，七組桌面驗收通過。從 3 × 1 灰階來源產生三張 4 × 1 PNG。指定尺寸線性是 [0,38,83,120]，指定尺寸精確最近鄰是 [0,60,60,120]，水平倍率 1.4 的線性是 [0,34,77,120]。三次皆逐像素讀回並復原，來源雜湊相同。[桌面報告](.build/evidence/processing-ui-20261129-084646-595/report.txt)
- **免安裝包**　`dist/20261129-084637-117/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `8431A77F0F7389E72074BD5F0BCFB051410AE3DA20A8DED934E27136EB735A93`。
- **盤點**　矩陣 59 列，含 27 列已離線驗證、3 列已實作待驗證、8 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 15　原生樣本旋轉與翻轉

- **OpenCV 對照**　同一靜態庫逐樣本驗證三種旋轉和三種翻轉，核對順、逆時針、尺寸及非 ±1 的翻轉碼。[原生探針](.build/evidence/raw-orientation/probe.txt)
- **入口**　C# `RotateRaw` 和 `FlipRaw` 回傳原生矩陣。保留深度與色序，90° 交換尺寸。桌面可串接影像處理頁「幾何」的旋轉與翻轉。
- **Release 與離線驗收**　21 項成品自測通過。新增驗收涵蓋 3 × 2 矩陣、單列／欄、16 位元四通道、40 位元組像素的翻轉及不支援的 90°、非法旋轉碼與來源不變。[Release 驗收](dist/20261129-084942-208/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓與啟動後，八組通過。3 × 2 依序旋轉 90°、左右翻轉，讀回 2 × 3 的 [20,80,40,100,60,120]，來源雜湊相同。較早兩次分別在既有另存按鈕等待逾時，加上等候診斷後，同一套件完整重跑通過。[桌面報告](.build/evidence/processing-ui-20261129-085139-235/report.txt)
- **免安裝包**　`dist/20261129-084942-208/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `984A8CC5F5F0D4E4E5AB380A7850C74493D558561C53488D4A5986FC00A1B31D`。
- **盤點**　矩陣 60 列，含 28 列已離線驗證、2 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 16　灰階、RGB 與透明色序轉換

- **OpenCV 對照**　同一靜態庫驗證 16U 換色序時保留 α 4567，補 α 為 65535。32F 的 BGR 灰階為 0.3105，補 α 為 1.0。[原生探針](.build/evidence/color-layouts/probe.txt)
- **入口**　C# `ConvertColor` 在灰階、BGR、RGB、BGRA、RGBA 間轉換。原生矩陣帶有 RGB／RGBA 標記，可轉成 BGRA 後用原始 PNG 編碼。原生 90° 旋轉改用 OpenCV 的軸順序轉置及翻轉，涵蓋舊轉置路徑拒收的寬像素。
- **Release 與離線驗收**　22 項成品自測通過。逐樣本覆蓋 25 種 8U 色序組合、16U α 為零時的原始色彩與 PNG 往返、32F 灰階及補值、原始矩陣 5 與 40 位元組像素的旋轉，以及錯誤型別與來源保護。[Release 驗收](dist/20261129-085741-562/verification.txt)
- **桌面回歸**　更新 README 後的 ZIP 乾淨解壓與啟動，八組通過。第一次桌面重跑在「處理分類」等候逾時，同一套件重跑完整通過，逾時原因待定位。[桌面報告](.build/evidence/processing-ui-20261129-085902-818/report.txt)
- **免安裝包**　`dist/20261129-085741-562/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `2B99B555EA04182997BDBA80E075DD2F2FA5F40D18129EC26AD70DBDD24C0DF5`。
- **盤點**　矩陣 61 列，含 29 列已離線驗證、2 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 17　BGR565 與 BGR555

- **OpenCV 對照**　同一靜態庫將 BGRA [31,135,213,1] 分別打包成 `23 D4` 與 `03 EA`。展開後的綠色分量分別為 132 與 128。BGR555 的非零 α 對應最高位元。[原生探針](.build/evidence/packed-color/probe.txt)
- **入口**　C# `PackColor` 打包 8U 灰階或彩色影像。`UnpackColor` 以指定格式讀入兩通道位元組，輸出可交給既有預覽與編碼入口。呼叫端需保存位元格式。
- **Release 與離線驗收**　23 項成品自測通過。比對兩種格式的五種來源排列與五種展開目的、固定原始位元、黑白端點、量化、α 閾值、無效輸入及展開後的 PNG 往返。[Release 驗收](dist/20261129-090226-205/verification.txt)
- **桌面回歸**　同一 ZIP 兩次乾淨解壓，各通過八組。先前數次重跑在控制項、復原或讀檔完成訊號上逾時。驗收腳本等待檔案作業完成及選單通知，加入原生控制項和狀態讀取，保留每個輸出與像素驗收。[首次通過](.build/evidence/processing-ui-20261129-090749-259/report.txt) [再次通過](.build/evidence/processing-ui-20261129-090842-099/report.txt)
- **免安裝包**　`dist/20261129-090226-205/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `4058096B023E77102480D7F3549480414911AF3BB13F797EB529FE2078DA7BE5`。
- **盤點**　矩陣 62 列，含 30 列已離線驗證、2 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 18　HSV 與 HLS

- **OpenCV 對照**　8U 青色的一般色相為 90，全範圍為 128。全範圍 8U 量化及回轉使用不同刻度，重建色彩可能偏差。32F 在兩種模式均使用角度。[原生探針](.build/evidence/hue-color/probe.txt)
- **入口**　C# `ToColorSpace` 與 `FromColorSpace` 支援一般及全範圍 HSV／HLS。原生矩陣保留 `ColorSpace`。可旋轉或縮放原始樣本，再轉回適合預覽或 PNG 的色序。
- **Release 與離線驗收**　24 項成品自測通過。核對 8U 的四種來源與四種目的色序、已知色相、量化、四通道補 α、PNG 往返及拒絕混用色彩空間。32F 的色相容差為 0.0001°，其餘分量為 0.000001。[Release 驗收](dist/20261129-091206-822/verification.txt)
- **桌面回歸**　同一 ZIP 乾淨解壓與正常啟動，八組通過。[桌面報告](.build/evidence/processing-ui-20261129-091219-400/report.txt)
- **免安裝包**　`dist/20261129-091206-822/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 為 `F49DCD8B9BAA84C7147FA582AFF6D5272577872B3D170A4F1A8D8D20C3F39038`。
- **盤點**　矩陣 63 列，含 31 列已離線驗證、2 列已實作待驗證、9 列待實作、18 列待盤點、1 列待實機驗證及 2 列平台不適用。

## 批次 19　XYZ、YCrCb 與三通道 YUV

- C# `ToColorSpace`／`FromColorSpace` 支援 8U、16U、32F 與四種 BGR／RGB 排列。YCrCb 及 YUV 可指定原生演算法提示。成品自測新增 `ComponentColorVerification.Run`，舊的 `vw_color_hue` 入口保留。
- 程式碼提交為 `7c5c877e05`。這次合併依使用者指示暫停建置與測試。

## 批次 20　AOI 輪廓分析

- 「AOI 輪廓分析」分頁提供灰階門檻、外輪廓、平面、兩層、完整樹及 LinkRuns 運算。輸出原尺寸 PNG、CSV 階層、外框、面積、封閉周長與原圖頂點。參見 [README.md](README.md)。
- C# 入口另驗證 32SC1 標籤，包括真實的圖幅外點與極端偏移。成品驗證超寬圖遭拒後保留目前來源、原圖雜湊及正常輸出。內部輪廓擷取完成後才套用回傳預算，密集雜訊可能在原生擷取階段使用較多記憶體。

## 批次 21　無階層輪廓及有號 LinkRuns

- 對應 OpenCV 不輸出階層的公開重載，桌面選擇「平面清單（無階層）」或「連結列（無階層）」。C# 入口另驗證 8SC1 LinkRuns、無階層標籤位移及來源不變。

## 批次 22　原生輪廓幾何

- C# `ContourGeometry` 提供 `approxPolyDP`、`convexHull`（頂點及原索引）、`minAreaRect` 和 `boxPoints`。成品驗證凹多邊形、旋轉矩形、退化集合、極端 Int32 偏移與數值限制。衍生結果的桌面疊繪及 CSV 待接。
- 交接整合套件自測 25 項全部通過。[成品自測](dist/20261129-091103-471/verification.txt) 前一份整合套件通過 9 組完整桌面測試。[桌面報告](.build/evidence/processing-ui-20261129-090908-798/report.txt) 最新套件的完整桌面回歸遇到控制項逾時。 最新套件通過基礎與輪廓專項。[最新專項報告](.build/evidence/processing-ui-20261129-091229-023/report.txt)
- 換機及 fork 分支資訊見 [HANDOFF.md](HANDOFF.md)。

## 批次 23　輪廓幾何桌面疊繪

- **入口**　「AOI 輪廓分析」可選凸包、指定 epsilon 的封閉簡化或最小旋轉框；PNG 疊圖及 CSV 使用同一組衍生頂點，原輪廓的量測及頂點保持原義。單點與共線旋轉框分別畫成點及線。CSV 負次像素座標以數值寫出。
- **建置**　此機 PATH 含 MinGW `cc.exe`，首次建置時 CMake 將其偵測為組譯器，錯誤加入 `pthread` 連結需求；建置腳本現明確使用 MSVC `cl.exe`，重新設定及完整建置通過。本機使用 .NET 11 SDK 建置 `net10.0-windows`。
- **成品自測**　28 項 PASS，包含凹多邊形、已知旋轉框、單點、共線點、退化疊圖像素及負次像素 CSV 回讀。[成品報告](dist/20261129-100831-389/verification.txt)
- **桌面驗收**　從乾淨 ZIP 操作三種選項，核對凹輪廓的 PNG 像素、CSV 衍生頂點、原輪廓及來源雜湊。包含編碼、門檻、縮放、旋轉與輪廓的完整桌面回歸通過。[完整報告](.build/evidence/processing-ui-20261129-100949-956/report.txt) [輪廓專項](.build/evidence/processing-ui-20261129-100904-374/report.txt)
- **免安裝包**　`dist/20261129-100831-389/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 `C748E4FC74E342937B20A51B3BBEDCC2244A5AE6E0E2850E1F1FA054A587291C`。產物僅保存在此電腦。

## 批次 24　輪廓矩與直線、橢圓擬合

- **入口**　「AOI 輪廓分析」提供輪廓矩質心、六種距離的直線擬合與標準／AMS／Direct 橢圓擬合。PNG 可疊繪質心及擬合形狀；CSV 匯出矩、Hu 矩、擬合狀態、結果及當次方法與參數。點數不足和零面積的結果明確標示。C# `ContourFeatures` 提供相同數值，使用相對座標計算並還原原圖位置。
- **限制**　輸入為 2D Int32 頂點，每軸跨度最多 2²⁴、每次最多 100 萬點；擬合使用 OpenCV Float32。此版本 `fitLine` 不支援 `DIST_C`；影像矩、浮點頂點及 3D 直線未接入。
- **成品自測**　30 項 PASS，包含平移與極端座標、輪廓方向、非對稱矩、退化狀態、離群直線、旋轉橢圓的軸長及角度、旋轉疊圖像素，以及 CSV 欄位與設定。[成品報告](dist/20261129-104611-301/verification.txt)
- **輪廓桌面驗收**　乾淨解壓同一 ZIP，操作三種橢圓、Welsch 直線及三個數值設定、質心與單點；回讀 PNG、CSV 與來源雜湊，並重跑原輪廓和衍生幾何操作。[桌面專項報告](.build/evidence/processing-ui-20261129-104723-728/report.txt)
- **完整桌面回歸**　包含編碼、來源 PNG、門檻、縮放、旋轉與輪廓的 11 組檢查通過。[完整報告](.build/evidence/processing-ui-20261129-104926-886/report.txt) 首次完整嘗試在 UI Automation 查詢時回報 `Could not open the process token`，重跑同一 ZIP 後通過；較早的嘗試也曾發生控制項等待逾時。
- **免安裝包**　`dist/20261129-104611-301/OpenCV-Vision-Workbench-CSharp-Windows-x64.zip`，SHA-256 `C5E0B8994B5FBA0C476A1BB1123430045C0AE2964C6DC05DB2610933F611A852`。產物僅保存在此電腦。

## 重跑

```powershell
./inventory-opencv.ps1
./build-windows.ps1 -OpenCvBuild ./.build/opencv
$zip = Get-ChildItem ./dist -Recurse -Filter OpenCV-Vision-Workbench-CSharp-Windows-x64.zip |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
./verify-processing-ui.ps1 -ZipPath $zip.FullName -CheckOpenCvEncoding -CheckOriginalPng -CheckBilevelPng -CheckThresholdMeasure -CheckResize -CheckAdvancedResize -CheckOrientation -CheckContours
```

沒有靜態庫快取時執行 `./build-windows.ps1`。桌面驗收需同一個 Windows 使用者工作階段。相同成品自測可重跑，不需遠端存取、相機或其他設備。`dist` 及 `.build` 內的驗收檔是產物，每個 checkout 以本節命令重新生成。

## 下一批　CIE Lab／Luv 與能力盤點

- 接續 PROC-023 的 Lab、Luv 與線性 RGB 選項，驗證黑白端點、色度與輸出 alpha。
- 待細分項包含其他影像基礎和繪圖 API、各媒體後端、模型及硬體依賴。完整待辦見覆蓋矩陣。
