# 測試矩陣與證據

2026-11-29：現行 source ABI2。以下 ABI1、歷史 UI、隔離腳本測試分開記錄；未取得最新整體報告不得標 PASS。

| 驗收項目 | 入口／證據 | 狀態 |
|---|---|---|
| ABI2 Release Solution、Native ABI/CTest、離線全套 | scripts/build.ps1、test.ps1、Verification.cs | PENDING 最新證據 |
| ABI2 file/folder metadata、取消、replay | ImageSourceVerification、Runtime/Storage 回歸 | PENDING 最新整合 |
| 棋盤角點/校正版本/有效期/去畸變 | CalibrationVerification | PENDING 最新整合 |
| Modbus 本機 TCP 封包/序號/ACK/重啟、pause boundary | ModbusVerification、Verification | PENDING 最新整合 |
| 原生工具、Recipe XML、Runtime、持久化及追溯、TCP journal | final-10000-retry-verification.txt | ABI1 PASS；ABI2 PENDING |
| Storage 故障注入、CSV、ZIP 還原、品質、Log、安全、離線授權 | 同上；StorageVerification 等 | ABI1 PASS；ABI2 PENDING |
| 初次 10k | final-10000-verification.txt | ABI1 FAIL（PASS22/FAIL1），保留 |
| 修正後 10k | final-10000-retry-verification.txt | ABI1 PASS24/FAIL0；10000 persisted、0 mismatch |
| ABI2 10k | scripts/benchmark.ps1 -Cycles 10000 | NOT_RUN（待最新證據） |
| 先前 UI smoke | current-ui.txt，13 條 PASS，DPI=96 | 歷史 PASS；ABI2 UI PENDING |
| 實際 Visual Studio Designer、所有按鈕、實際多螢幕 DPI | 人工操作 | NOT_RUN |
| 新手 10 分鐘獨立操作 | 真實使用者 | NOT_RUN |
| 8h / 24h soak | scripts/soak-test.ps1 -Seconds 28800 / 86400 | NOT_RUN |
| 百萬筆 Query/Count/Export、故障與 OS 斷電重啟 | 隔離資料／VM | NOT_RUN |
| 實際相機/PLC/MES/光學/標準件/客戶真值 | 實體設備及授權 | BLOCKED |
| PowerShell AST、命令與 failure exit | PS5.1/PS7、非零退出 | PASS（腳本檢查） |
| Inno Setup 6.7.1 隔離 fixture | ISCC compile、NotSigned | PASS（僅文字 fixture，非產品） |
| 最新開發版 self-contained ZIP/SHA/SBOM 與完整產品 installer | publish.ps1、installer.ps1 | PENDING/NOT_RUN |
| 乾淨 Windows 安裝、啟動、升級、卸載、資料保留 | 隔離 OS | NOT_RUN |
| 商用 Inno 授權及簽章 | 編譯器 Non-commercial use only | BLOCKED |

證據均保留在 `.build/evidence/` 或各次獨立發行 stage。主代理需追加實際命令、退出碼、版本、完整輸出及截圖；不得覆寫舊報告。數據見 [BENCHMARK](BENCHMARK.md)。
