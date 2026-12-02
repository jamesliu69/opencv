# VisionPro — 工業 AOI 離線開發版

Windows x64 WinForms，.NET 10 LTS，原生 C++ OpenCV ABI 2，P/Invoke/SafeHandle。正式參數及結果採 XML/TXT/CSV、原圖與 ZIP；無資料庫、無第三方 C# OpenCV wrapper。VisionPro 為暫定代號，非 Cognex 產品。**現階段是 DEVELOPMENT Alpha，商用 gate 尚未通過。**

## 現行原始碼能力（ABI 2）

- 工程設定、離線生產、History／Quality，固定 Designer 控件、F11/Esc、快速設定精靈；矩形及八種幾何 ROI（幾何遮罩限亮／暗／基準差異工具）、Undo/Redo、線性／DAG 條件分支與有界平行、逐步預覽。原始 DN、放大鏡、十字準線、座標及疊圖。
- AOI：亮／暗區、GoldenDifference、品質、Blob 與輪廓、模板角度／尺度定位、ORB/SIFT、Caliper、線／圓／橢圓擬合、Lab 色差、環形內外徑、雙邊緣線段、平面輪廓面積、QR、工業條碼、OCR/OCV、原生前處理。獨立影像幾何變換不會直接改變正式檢測座標。
- AI：本機 ONNX Runtime CPU 分類、物件偵測、語意分割、異常檢測；模型版本及資源雜湊鎖定，獨立真值評估（分類/異常混淆統計、AP50/mAP50、mIoU）；詳 [AI 空間評估](docs/user/AI_SPATIAL_EVALUATION.md)。不代表實際客戶精度或已完成訓練。
- FileImageSource / FolderReplayImageSource：單檔與有限資料夾重播，實際 native 解碼 metadata（CameraId、FrameId、TriggerId、RequestId、時間、像素格式、尺寸、stride）；保留原始編碼影像，顯示與演算法分離。
- 單工件 Runtime；暫停在工件邊界，停止/取消/逾時不假 OK；必要結果持久化失敗進入 Faulted，健康檢查後受控復原。原生呼叫不是硬即時可中斷。
- Recipe XML/XSD、不可變發布版本、SHA-256、草稿衝突防護、版本比較、自含資源 ZIP、還原草稿。取像尺寸/格式/邏輯相機限制、手動光源宣告。棋盤、ChArUco、圓點內參、去畸變及平面校正嵌入正式 Recipe；受校正凸包、效期、影像平面與標準件驗證約束。環形量測僅 px；實體 mm/mm² 限適用的平面線段／輪廓。
- 本機 TCP JSON wire、Modbus TCP localhost 0x03/0x06/0x10、Serial 雙向模擬、OPC UA localhost 真實交握、MES 本機 HTTP 與持久 Outbox、序號、去重、ACK、重送及復原；不是現場設備驗收。單檔/資料夾相機模擬與 Windows 相機預覽程式能力，不自動連接實機。
- History 精確版本、來源/疊圖、離線重檢、事件時間軸；結果及完整資料根 ZIP/SHA-256、獨立目錄還原、容量 gate、條件式自動備份。品質報表有日/時/週/月產量與良率、NG Pareto、Histogram、量測、SPC 規格與分組設定、Xbar-R、能力及 CSV；條件不足明示原因。
- 分類 Serilog TXT rolling、搜尋、管理員預覽確認的分類 Log 保留、XML 帳號/角色/稽核及離線 P-256 簽章 XML 授權。預設永久保留，正式客戶政策需另行設定；不刪除未確認 MES 或受保護資料。

- Recipe XML/XSD、不可變發布版本、SHA-256、匯入/匯出及還原草稿。棋盤相機內參校正、角點/RMS、版本、有效期與同尺寸 8-bit 去畸變預覽；Recipe 可綁定校正版本（發布與載入 fail-closed），檢測時金樣本與候選影像皆先去畸變；校正可記錄公制尺度與夾具原點，模板定位與 Caliper 並陳 mm 與 px（mm 僅為尺度換算，未經實機標準件驗證）。
- 本機 TCP JSON wire 與 XML request journal；Modbus TCP localhost 模擬核心與操作視窗（限定 MBAP、0x03/0x06/0x10、序號、ACK、重啟復原），不是實體 PLC driver。實際硬體及完整最新 UI 驗收待完成。
- History 篩選、原圖/疊圖、CSV、ZIP 備份及還原至新目錄；品質報表視窗顯示日良率、NG Pareto、量測統計及能力/SPC Xbar-R 數據，並匯出 CSV。SPC 規格（上下限、量測條件、確認旗標、子組方式）由主從式固定控件對話框輸入並以 XML 保存；Cp/Cpk/Pp/Ppk 要求上下限齊備、合理分組及條件，缺條件時明示原因。
- 工具可設多個矩形 ROI（亮度/暗點/金樣本差異/影像品質/QR）：每個 ROI 個別套用限制、全部通過才 OK，清單與畫布同步編輯；單一 ROI 配方檔案內容不變。
- 分類 Serilog TXT rolling、Log 搜尋、本機 XML 帳號/角色與僅附加雜湊鏈稽核檔、離線 P-256 簽章 XML 授權。獨立的完整資料根 ZIP 備份/清單驗證/新目錄還原、容量與間隔式自動備份、Log 保留與原圖/CSV 無損封存入口；資料維護視窗專責管理員稽核保護與壓縮；儲存容量不足時不取像且不回報 OK。

## 使用及建置

預設資料根為 `%ProgramData%\VisionPro`，與安裝位置分離。每次啟動直接以 `user`（操作員）進入主畫面。需要工程設定時，按「切換為 admin」；只有已設定管理員密碼時才會詢問。使用工程設定建立配方，以獨立良/不良品驗證，儲存並發布；離線生產選發布版本、批號及序號，單檔或資料夾重播。History 選擇紀錄查看結果及來源 metadata。詳見 [快速入門](docs/user/QUICK_START.md) 與 [操作手冊](docs/user/USER_GUIDE.md)。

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
# 百萬筆歷史查詢量測：約 70 分鐘、約 16 GB 暫存 fixture，無明文時間預算。
.\scripts\scale-test.ps1 -Rows 1000000
```

共用 `build-windows.ps1` 檢查 build-lock.json（OpenCV source pin、SDK 11.0.100、runtime 10.0.15、ABI 2、MSVC、CMake、Ninja）；可指定 `-OpenCvBuild` 使用相符的 cache，必須包含 core,imgproc,imgcodecs,objdetect,calib,video；不相符即停止。保存 build.log、CTest log/XML、verification.txt；publish 通過才產生 DEVELOPMENT self-contained ZIP、SHA-256、SBOM 與 manifest。安裝腳本要求已驗證的發布資料，產 unsigned DEVELOPMENT 安裝包（Program Files 與 ProgramData 分離；不封裝 LicenseIssuer 私鑰工具）。本機 Inno Setup 6.7.1 編譯器明示 Non-commercial use only；隔離 fixture compile 已 PASS，正式產品安裝包及實際安裝/升級/解除安裝未驗收。

`scripts/build.ps1` 於 2026-11-29 續作時新建（舊文件曾引用，但該檔案此前並不存在）；上層 OpenCV 儲存庫 `.gitignore` 的 `build*` 規則會忽略它，提交須 `git add -f scripts/build.ps1`。`build-lock.json` 的 CMake/Ninja pin 維持 Kitware 獨立版（`4.3.1`、`1.13.0.git.kitware.jobserver-pipe-1`），對應二進位位於 `.build/tool-cache`，由 `build-windows.ps1` 自動加入 PATH；勿改用 VS 2026 內附版（`4.3.1-msvc1`、`1.13.2`），版號不符會使建置在 CMake 檢查即停止。

## 驗證狀態

2026-11-29 ABI2 功能擴充工作樹短測：Native CTest 12/12（`.build/composite-native/ctest.log`）、Release 0 warning/0 error（`.build/evidence/feature-expansion-build-14.txt`）、Managed 64/0、100 筆 persisted/0 mismatch（`feature-expansion-regression-11.txt`）、UI smoke 54 PASS、96 DPI（`feature-expansion-ui-08.txt`）。後續程式變更須重跑；實際版本及限制以 [測試矩陣](docs/qa/TEST_MATRIX.md) 為準。

2026-11-29 續作（`71e5e15b6b` 之後的本機變更）：`.\scripts\build.ps1 -Cycles 100` → 0 warning/0 error、CTest 3/3、`TOTAL PASS=37; FAIL=0`（`dist/build-20261129-191254-438-539e043d`）；`.\scripts\test.ps1` → `TOTAL PASS=37; FAIL=0`（`.build/evidence/test-20261129-191039-793-c75ff8ed`）；`.\scripts\verify-ui.ps1` → 183 PASS、11 個對話框於 1366×768 完整顯示（`.build/evidence/ui-20261129-191724-721-e9babdf5`）；`.\scripts\benchmark.ps1 -Cycles 10000` → 37/0、10000 persisted、0 mismatch、168.8 s（`.build/evidence/benchmark-20261129-191330-438-74f1356a`）；百萬筆歷史查詢量測 `.\scripts\scale-test.ps1` → 功能 PASS=18、無明文預算（`.build/evidence/scale-test-20261129-170419-219-6a94ca44`，於隔離副本執行）。新增回歸涵蓋校正綁定、SPC 規格、資料維護、自動備份排程、儲存容量、稽核雜湊鏈、歷史分頁與幾何量測原語。每工具多 ROI 與對話框放大上限加入後重跑：`.\scripts\test.ps1` → `TOTAL PASS=38; FAIL=0`（`.build/evidence/test-20261129-205844-358-bb0352ec`）；`.\scripts\verify-ui.ps1` → 218 PASS（`.build/evidence/ui-20261129-205917-170-bcef8ac8`）。2026-12-02 審查修復（HEAD `d2e39ceacf` 之後；管理員切換套用帳號鎖定、相機／Serial／AI 匯入稽核、撤權取消 AI 匯入、閒置登出稽核、正式紀錄 ErrorCode）後重跑：`.\scripts\test.ps1` → `TOTAL PASS=82; FAIL=0`（`.build/evidence/test-20261202-082529-021-45a7e6f1`）；`.\scripts\verify-ui.ps1` → 265 PASS（`.build/evidence/ui-20261202-082615-292-f88f3b9b`）。再加入儲存安全修復（Results 備份拒絕 junction 與未知版面、`DaySeal.txt` 封存標記、還原解壓上限、破壞性操作日誌與稽核、清除日期檢查）後重跑：`.\scripts\test.ps1` → `TOTAL PASS=83; FAIL=0`（`.build/evidence/test-20261202-085255-949-e6e0b5dc`）；`.\scripts\verify-ui.ps1` → 265 PASS（`.build/evidence/ui-20261202-085342-708-aca7ea31`）。
2026-11-29 的 **ABI 1 檔案儲存修正版** 10,000 次報告：`.build/evidence/final-10000-retry-verification.txt`，PASS=24、FAIL=0、persisted=10000、mismatched=0，489.526 s、mean 48.921 ms、p95 96.638 ms、p99 166.723 ms。64×64 PNG、兩工具、存原圖、無疊圖；初次 FAIL 報告 `final-10000-verification.txt` 保留。此證據不代表 ABI 2。最新 ABI 2 整體回歸/長測/商用發行均未確認通過。

歷史 ABI1 檔案儲存修正版 10k：`.build/evidence/final-10000-retry-verification.txt` 24/0、10000 persisted、0 mismatch；初次 FAIL 保留。較早 ABI2 commit b48fa91e 的兩輪 10k、self-contained 與 unsigned DEVELOPMENT installer 編譯亦有原始證據；均非當前擴充版的發行證據。2026-12-02 合併後（HEAD `d1815640f0`）已重跑 publish 與 installer 編譯：`dist/publish-20261202-085732-693-308b3e4e`（CTest 13/13、83/0、10000 persisted、0 mismatch）與 `dist/installer/installer-development-20261202-090149-772-d21987e9`（Inno Setup 7.1.0、未簽章、Non-commercial use only），屬 DEVELOPMENT 證據而非商用發行。歷史 TCP journal File.Replace 失敗已修正並保留原報告。詳 [效能報告](docs/qa/BENCHMARK.md)；發行以該版本自身報告為準。

未驗收：百萬筆、實體相機/PLC/MES、標準件與客戶樣本、乾淨 Windows、實際 Visual Studio Designer、多螢幕 DPI、10 分鐘真實新手操作、商業授權/簽章/商標。參見 [Roadmap](ROADMAP.md)、[測試矩陣](docs/qa/TEST_MATRIX.md) 與 [效能報告](docs/qa/BENCHMARK.md)。

未驗收：8h/24h（本輪依指示略過）、百萬筆效能預算、實體相機/PLC/MES、標準件與客戶樣本、乾淨 Windows、實際 Visual Studio Designer、多螢幕 DPI、10 分鐘真實新手操作、商業授權/簽章/商標。參見 [Roadmap](ROADMAP.md)、[測試矩陣](docs/qa/TEST_MATRIX.md) 與 [效能報告](docs/qa/BENCHMARK.md)。
