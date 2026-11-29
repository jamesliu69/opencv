# 測試矩陣與證據

2026-11-29：現行 source ABI2，HEAD `b48fa91e8c37902b796af163349e1a65600a5ef2`。以下 ABI1、歷史 UI、隔離腳本測試分開記錄；未取得最新整體報告不得標 PASS。

最新 ABI2 同版本證據（全部於同一工作樹、同一 Native DLL 產出，詳 [BENCHMARK](BENCHMARK.md)）：

- **B** = `.build/evidence/build-20261129-140442-124-0a4d0484/`（build.ps1：build.log、ctest.log/xml、verification.txt）
- **U** = `.build/evidence/ui-20261129-140610-890-7b0bfdd6/`（verify-ui.ps1：ui-report.txt、截圖）
- **K** = `.build/evidence/benchmark-20261129-140652-671-a1dc3ddc/`（benchmark.ps1 -Cycles 10000）
- **P** = `dist/publish-20261129-141609-101-4fc21909/`（publish.ps1：self-contained、verification.txt、bom.json、build-manifest.json、ZIP+.sha256）
- **I** = `dist/installer/installer-development-20261129-142437-964-582385c8/`（installer.ps1：Setup.exe+.sha256、installer-build.log）

| 驗收項目 | 入口／證據 | 狀態 |
|---|---|---|
| ABI2 Release Solution、Native ABI/CTest、離線全套 | scripts/build.ps1、test.ps1、Verification.cs | **PASS**（B）：0 warning/0 error、CTest 3/3、TOTAL 29/0 |
| ABI2 file/folder metadata、取消、replay | ImageSourceVerification、Runtime/Storage 回歸 | **PASS**（B、K） |
| 棋盤角點/校正版本/有效期/去畸變 | CalibrationVerification | **PASS**（B、K）；世界座標/Recipe 綁定仍 PENDING |
| Modbus 本機 TCP 封包/序號/ACK/重啟、pause boundary | ModbusVerification、Verification | **PASS**（B、K）；實機 BLOCKED |
| 原生工具、Recipe XML、Runtime、持久化及追溯、TCP journal | B、K verification.txt | **PASS**（ABI2）；含間歇失敗修正，見 BENCHMARK |
| Storage 故障注入、CSV、ZIP 還原、品質、Log、安全、離線授權 | 同上；StorageVerification 等 | **PASS**（ABI2） |
| 初次 10k | final-10000-verification.txt | ABI1 FAIL（PASS22/FAIL1），保留 |
| 修正後 10k | final-10000-retry-verification.txt | ABI1 PASS24/FAIL0；10000 persisted、0 mismatch |
| ABI2 10k（framework-dependent） | scripts/benchmark.ps1 -Cycles 10000 | **PASS**（K）：29/0、10000 persisted、0 mismatch、448.9 s |
| ABI2 10k（self-contained 發行包） | publish.ps1 內建 | **PASS**（P）：29/0、10000 persisted、0 mismatch、374.3 s |
| ABI2 UI smoke | verify-ui.ps1 | **PASS**（U）：23 條、DPI=96、1366×768/1920×1080、10 dialog |
| 實際 Visual Studio Designer、所有按鈕、實際多螢幕 DPI | 人工操作 | NOT_RUN |
| 新手 10 分鐘獨立操作 | 真實使用者 | NOT_RUN |
| 8h / 24h soak | scripts/soak-test.ps1 -Seconds 28800 / 86400 | NOT_RUN |
| 百萬筆 Query/Count/Export、故障與 OS 斷電重啟 | 隔離資料／VM | NOT_RUN |
| 實際相機/PLC/MES/光學/標準件/客戶真值 | 實體設備及授權 | BLOCKED |
| PowerShell AST、命令與 failure exit | PS5.1/PS7、非零退出 | PASS（腳本檢查）；本輪 build/ui/benchmark/publish/installer 五腳本實際執行皆 exit 0 |
| Inno Setup 6.7.1 隔離 fixture | ISCC compile、NotSigned | PASS（僅文字 fixture，非產品） |
| 完整產品 installer 編譯（首次以真實 payload） | installer.ps1 | **PASS 編譯**（I）：39.8 MB、NotSigned；安裝/升級/卸載 NOT_RUN |
| 開發版 self-contained ZIP/SHA/SBOM | publish.ps1 | **PASS**（P）：304 檔案、CycloneDX 1.5、8 components |
| 乾淨 Windows 安裝、啟動、升級、卸載、資料保留 | 隔離 OS | NOT_RUN |
| 商用 Inno 授權及簽章 | 編譯器 Non-commercial use only | BLOCKED |

證據均保留在 `.build/evidence/` 或各次獨立發行 stage。主代理需追加實際命令、退出碼、版本、完整輸出及截圖；不得覆寫舊報告。數據見 [BENCHMARK](BENCHMARK.md)。
