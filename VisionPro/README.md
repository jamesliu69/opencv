# VisionPro — 工業 AOI 離線開發版

Windows x64 WinForms，.NET 10 LTS，原生 C++ OpenCV ABI 2，P/Invoke/SafeHandle。正式參數及結果採 XML/TXT/CSV、原圖與 ZIP；無資料庫、無第三方 C# OpenCV wrapper。VisionPro 為暫定代號，非 Cognex 產品。**現階段是 DEVELOPMENT Alpha，商用 gate 尚未通過。**

## 現行原始碼能力（ABI 2）

- 工程設定、離線生產、History／Quality，固定 Designer 控件、F11/Esc、快速設定精靈；矩形及八種幾何 ROI（幾何遮罩限亮／暗／基準差異工具）、Undo/Redo、線性／DAG 條件分支與有界平行、逐步預覽。原始 DN、放大鏡、十字準線、座標及疊圖。
- AOI：亮／暗區、GoldenDifference、品質、Blob 與輪廓、模板角度／尺度定位、ORB/SIFT、Caliper、線／圓／橢圓擬合、Lab 色差、環形內外徑、雙邊緣線段、平面輪廓面積、QR、工業條碼、OCR/OCV、原生前處理。獨立影像幾何變換不會直接改變正式檢測座標。
- AI：本機 ONNX Runtime CPU 分類、物件偵測、語意分割、異常檢測；模型版本及資源雜湊鎖定，獨立真值評估（分類/異常混淆統計、AP50/mAP50、mIoU）；詳 [AI 空間評估](docs/user/AI_SPATIAL_EVALUATION.md)。不代表實際客戶精度或已完成訓練。
- FileImageSource / FolderReplayImageSource：單檔與有限資料夾重播，實際 native 解碼 metadata（CameraId、FrameId、TriggerId、RequestId、時間、像素格式、尺寸、stride）；保留原始編碼影像，顯示與演算法分離。
- 單工件 Runtime；暫停在工件邊界，停止/取消/逾時不假 OK；必要結果持久化失敗進入 Faulted，健康檢查後受控復原。原生呼叫不是硬即時可中斷。
- Recipe XML/XSD、不可變發布版本、SHA-256、草稿衝突防護、版本比較、自含資源 ZIP、還原草稿。取像尺寸/格式/邏輯相機限制、手動光源宣告。棋盤、ChArUco、圓點內參、去畸變及平面校正嵌入正式 Recipe；受校正凸包、效期、影像平面與標準件驗證約束。環形量測僅 px；實體 mm/mm² 限適用的平面線段／輪廓。
- 本機 TCP JSON wire、Modbus TCP localhost 0x03/0x06/0x10、Serial 雙向模擬、MES 本機 HTTP 與持久 Outbox、序號、去重、ACK、重送及復原；不是現場設備驗收。單檔/資料夾相機模擬與 Windows 相機預覽程式能力，不自動連接實機。
- History 精確版本、來源/疊圖、離線重檢、事件時間軸；結果及完整資料根 ZIP/SHA-256、獨立目錄還原、容量 gate、條件式自動備份。品質報表有日/時/週/月產量與良率、NG Pareto、Histogram、量測、SPC 規格與分組設定、Xbar-R、能力及 CSV；條件不足明示原因。
- 分類 Serilog TXT rolling、搜尋、管理員預覽確認的分類 Log 保留、XML 帳號/角色/稽核及離線 P-256 簽章 XML 授權。預設永久保留，正式客戶政策需另行設定；不刪除未確認 MES 或受保護資料。

## 使用及建置

預設資料根為 `%ProgramData%\VisionPro`，與安裝位置分離。首次建立管理員（無預設密碼），再登入。使用工程設定建立配方，以獨立良/不良品驗證，儲存並發布；離線生產選發布版本、批號及序號，單檔或資料夾重播。History 選擇紀錄查看結果及來源 metadata。詳見 [快速入門](docs/user/QUICK_START.md) 與 [操作手冊](docs/user/USER_GUIDE.md)。

PowerShell（從產品根目錄執行）：

```powershell
.\scripts\build.ps1 -Cycles 100
.\scripts\test.ps1
.\scripts\benchmark.ps1 -Cycles 100 # 開發短測；10k 僅明確選擇時
.\scripts\verify-ui.ps1
# 明確選擇執行長測；先確認隔離資料磁碟容量。
.\scripts\soak-test.ps1 -Seconds 60 # 選用短時間診斷
$zip = .\scripts\publish.ps1
.\scripts\installer.ps1 -PublishDirectory (Join-Path (Split-Path -Parent $zip) 'VisionPro')
```

共用 `build-windows.ps1` 檢查 build-lock.json（OpenCV source pin、SDK 11.0.100、runtime 10.0.15、ABI 2、MSVC、CMake、Ninja）；可指定 `-OpenCvBuild` 使用相符的 cache，必須包含 core,imgproc,imgcodecs,objdetect,calib,video；不相符即停止。保存 build.log、CTest log/XML、verification.txt；publish 通過才產生 DEVELOPMENT self-contained ZIP、SHA-256、SBOM 與 manifest。安裝腳本要求已驗證的發布資料，產 unsigned DEVELOPMENT 安裝包（Program Files 與 ProgramData 分離；不封裝 LicenseIssuer 私鑰工具）。本機 Inno Setup 6.7.1 編譯器明示 Non-commercial use only；隔離 fixture compile 已 PASS，正式產品安裝包及實際安裝/升級/解除安裝未驗收。

## 驗證狀態

2026-11-29 ABI2 功能擴充工作樹短測：Native CTest 12/12（`.build/composite-native/ctest.log`）、Release 0 warning/0 error（`.build/evidence/feature-expansion-build-14.txt`）、Managed 64/0、100 筆 persisted/0 mismatch（`feature-expansion-regression-11.txt`）、UI smoke 54 PASS、96 DPI（`feature-expansion-ui-08.txt`）。後續程式變更須重跑；實際版本及限制以 [測試矩陣](docs/qa/TEST_MATRIX.md) 為準。

歷史 ABI1 檔案儲存修正版 10k：`.build/evidence/final-10000-retry-verification.txt` 24/0、10000 persisted、0 mismatch；初次 FAIL 保留。較早 ABI2 commit b48fa91e 的兩輪 10k、self-contained 與 unsigned DEVELOPMENT installer 編譯亦有原始證據；均非當前擴充版的發行證據。歷史 TCP journal File.Replace 失敗已修正並保留原報告。詳 [效能報告](docs/qa/BENCHMARK.md)；發行以該版本自身報告為準。

未驗收：百萬筆、實體相機/PLC/MES、標準件與客戶樣本、乾淨 Windows、實際 Visual Studio Designer、多螢幕 DPI、10 分鐘真實新手操作、商業授權/簽章/商標。參見 [Roadmap](ROADMAP.md)、[測試矩陣](docs/qa/TEST_MATRIX.md) 與 [效能報告](docs/qa/BENCHMARK.md)。
