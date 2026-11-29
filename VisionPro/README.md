# VisionPro — 工業 AOI 離線開發版

Windows x64 WinForms，.NET 10 LTS，原生 C++ OpenCV ABI 2，P/Invoke/SafeHandle。正式參數及結果採 XML/TXT/CSV、原圖與 ZIP；無資料庫、無第三方 C# OpenCV wrapper。VisionPro 為暫定代號，非 Cognex 產品。**現階段是 DEVELOPMENT Alpha，商用 gate 尚未通過。**

## 現行原始碼能力（ABI 2）

- 工程設定、離線生產、History，固定 Designer 控件、F11/Esc、矩形 ROI、快速設定精靈；亮/暗區、GoldenDifference、ImageQuality、QR、TemplateLocation、Caliper 七種工具。
- FileImageSource / FolderReplayImageSource：單檔與有限資料夾重播，實際 native 解碼 metadata（CameraId、FrameId、TriggerId、RequestId、時間、像素格式、尺寸、stride）；保留原始編碼影像，顯示與演算法分離。
- 單工件 Runtime；暫停在工件邊界，停止/取消/逾時不假 OK；必要結果持久化失敗進入 Faulted，健康檢查後受控復原。原生呼叫不是硬即時可中斷。
- Recipe XML/XSD、不可變發布版本、SHA-256、匯入/匯出及還原草稿。棋盤相機內參校正、角點/RMS、版本、有效期與同尺寸 8-bit 去畸變預覽；Recipe 可綁定校正版本（發布與載入 fail-closed），檢測時金樣本與候選影像皆先去畸變；校正可記錄公制尺度與夾具原點，模板定位與 Caliper 並陳 mm 與 px（mm 僅為尺度換算，未經實機標準件驗證）。
- 本機 TCP JSON wire 與 XML request journal；Modbus TCP localhost 模擬核心與操作視窗（限定 MBAP、0x03/0x06/0x10、序號、ACK、重啟復原），不是實體 PLC driver。實際硬體及完整最新 UI 驗收待完成。
- History 篩選、原圖/疊圖、CSV、ZIP 備份及還原至新目錄；品質報表視窗顯示日良率、NG Pareto、量測統計及能力/SPC Xbar-R 數據，並匯出 CSV。SPC 規格（上下限、量測條件、確認旗標、子組方式）由主從式固定控件對話框輸入並以 XML 保存；Cp/Cpk/Pp/Ppk 要求上下限齊備、合理分組及條件，缺條件時明示原因。
- 工具可設多個矩形 ROI（亮度/暗點/金樣本差異/影像品質/QR）：每個 ROI 個別套用限制、全部通過才 OK，清單與畫布同步編輯；單一 ROI 配方檔案內容不變。
- 分類 Serilog TXT rolling、Log 搜尋、本機 XML 帳號/角色與僅附加雜湊鏈稽核檔、離線 P-256 簽章 XML 授權。資料維護視窗提供全資料根 ZIP 備份、清單驗證、新目錄還原、保留清理與每日自動備份；儲存容量不足時不取像且不回報 OK。

## 使用及建置

預設資料根為 `%ProgramData%\VisionPro`，與安裝位置分離。首次建立管理員（無預設密碼），再登入。使用工程設定建立配方，以獨立良/不良品驗證，儲存並發布；離線生產選發布版本、批號及序號，單檔或資料夾重播。History 選擇紀錄查看結果及來源 metadata。詳見 [快速入門](docs/user/QUICK_START.md) 與 [操作手冊](docs/user/USER_GUIDE.md)。

PowerShell（從產品根目錄執行）：

```powershell
.\scripts\build.ps1 -Cycles 100
.\scripts\test.ps1
.\scripts\benchmark.ps1 -Cycles 10000
.\scripts\verify-ui.ps1
# 明確選擇執行長測；先確認隔離資料磁碟容量。
.\scripts\soak-test.ps1 -Seconds 28800
.\scripts\soak-test.ps1 -Seconds 86400
$zip = .\scripts\publish.ps1
.\scripts\installer.ps1 -PublishDirectory (Join-Path (Split-Path -Parent $zip) 'VisionPro')
# 百萬筆歷史查詢量測：約 70 分鐘、約 16 GB 暫存 fixture，無明文時間預算。
.\scripts\scale-test.ps1 -Rows 1000000
```

共用 `build-windows.ps1` 檢查 build-lock.json（OpenCV source pin、SDK 11.0.100、runtime 10.0.15、ABI 2、MSVC、CMake、Ninja）；可指定 `-OpenCvBuild` 使用相符的 cache，必須包含 core,imgproc,imgcodecs,objdetect,calib,video；不相符即停止。保存 build.log、CTest log/XML、verification.txt；publish 通過才產生 DEVELOPMENT self-contained ZIP、SHA-256、SBOM 與 manifest。安裝腳本要求已驗證的發布資料，產 unsigned DEVELOPMENT 安裝包（Program Files 與 ProgramData 分離；不封裝 LicenseIssuer 私鑰工具）。本機 Inno Setup 6.7.1 編譯器明示 Non-commercial use only；隔離 fixture compile 已 PASS，正式產品安裝包及實際安裝/升級/解除安裝未驗收。

`scripts/build.ps1` 於 2026-11-29 續作時新建（舊文件曾引用，但該檔案此前並不存在）；上層 OpenCV 儲存庫 `.gitignore` 的 `build*` 規則會忽略它，提交須 `git add -f scripts/build.ps1`。`build-lock.json` 的 CMake/Ninja pin 已改為本機實際可用的 VS 2026 內附版本（`4.3.1-msvc1`、`1.13.2`）。

## 驗證狀態

2026-11-29 續作（`71e5e15b6b` 之後的本機變更）：`.\scripts\build.ps1 -Cycles 100` → 0 warning/0 error、CTest 3/3、`TOTAL PASS=37; FAIL=0`（`dist/build-20261129-191254-438-539e043d`）；`.\scripts\test.ps1` → `TOTAL PASS=37; FAIL=0`（`.build/evidence/test-20261129-191039-793-c75ff8ed`）；`.\scripts\verify-ui.ps1` → 183 PASS、11 個對話框於 1366×768 完整顯示（`.build/evidence/ui-20261129-191724-721-e9babdf5`）；`.\scripts\benchmark.ps1 -Cycles 10000` → 37/0、10000 persisted、0 mismatch、168.8 s（`.build/evidence/benchmark-20261129-191330-438-74f1356a`）；百萬筆歷史查詢量測 `.\scripts\scale-test.ps1` → 功能 PASS=18、無明文預算（`.build/evidence/scale-test-20261129-170419-219-6a94ca44`，於隔離副本執行）。新增回歸涵蓋校正綁定、SPC 規格、資料維護、自動備份排程、儲存容量、稽核雜湊鏈、歷史分頁與幾何量測原語。每工具多 ROI 與對話框放大上限加入後重跑：`.\scripts\test.ps1` → `TOTAL PASS=38; FAIL=0`（`.build/evidence/test-20261129-205844-358-bb0352ec`）；`.\scripts\verify-ui.ps1` → 218 PASS（`.build/evidence/ui-20261129-205917-170-bcef8ac8`）。
2026-11-29 的 **ABI 1 檔案儲存修正版** 10,000 次報告：`.build/evidence/final-10000-retry-verification.txt`，PASS=24、FAIL=0、persisted=10000、mismatched=0，489.526 s、mean 48.921 ms、p95 96.638 ms、p99 166.723 ms。64×64 PNG、兩工具、存原圖、無疊圖；初次 FAIL 報告 `final-10000-verification.txt` 保留。此證據不代表 ABI 2。最新 ABI 2 整體回歸/長測/商用發行均未確認通過。

ABI 2 整合短回歸 `.build/evidence/abi2-journal-retry.txt`：29 PASS、0 FAIL、100 次保存、0 錯配；先前 TCP journal File.Replace 鎖定失敗已修復，保留 `.build/evidence/abi2-full-regression.txt` 原始失敗報告。UI 版面修正版 `.build/evidence/abi2-ui-layout-fix.txt`：23 項 PASS，DPI=96，包含批次暫停/繼續及真實資料顯示。發行時以該發行目錄內 `verification.txt` 與 `ctest.xml` 為精確版本證據。

未驗收：8h/24h（本輪依指示略過）、百萬筆效能預算、實體相機/PLC/MES、標準件與客戶樣本、乾淨 Windows、實際 Visual Studio Designer、多螢幕 DPI、10 分鐘真實新手操作、商業授權/簽章/商標。參見 [Roadmap](ROADMAP.md)、[測試矩陣](docs/qa/TEST_MATRIX.md) 與 [效能報告](docs/qa/BENCHMARK.md)。
