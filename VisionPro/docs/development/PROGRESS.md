# 開發進度（2026-11-29）

目前原始碼為 ABI 2。Native/Imaging 新增實際影像 layout/metadata、有限檔案重播，Runtime 單工件/工件邊界 pause、結果 XML/CSV metadata correlation。Calibration 模組棋盤角點/內參/RMS/版本/有效期/去畸變預覽；ModbusLoopbackServer/Client 提供限定 localhost 協議與序號交握、持久化 journal。未接實際相機/PLC/MES；校正未整合正式世界座標量測。

Recipe XML/XSD、不可變發布、檔案交易/日 CSV、原圖與疊圖、SHA-256、pending recovery、ZIP 備份/新目錄還原、品質統計/CSV、Serilog TXT 與 LogViewer、本機權限/稽核、離線授權、固定 Designer 表單均有原始碼。History 已有還原及品質匯出入口；完整 SPC 規格/分組 UI 仍待完成。最新整體測試證據由主代理追加。

## 已確認歷史證據

- ABI1 檔案儲存修正版 `.build/evidence/final-10000-retry-verification.txt`，PASS24/FAIL0，persisted10000、mismatched=0、489.526 s、mean 48.921、p95 96.638、p99 166.723 ms；原始報告同時標記 8h/24h、實機、乾淨 Windows、10 分鐘新手驗收 NOT RUN。
- 初次 `final-10000-verification.txt` PASS22/FAIL1 保留；不得以成功重試刪除失敗或把 ABI1 報告改標 ABI2。更早 `integration-10000.txt` 僅為歷史基線。
- `current-ui.txt` 先前 UI smoke 有 13 條 PASS、DPI=96、截圖目錄；實際 Designer/多螢幕/人工操作仍未執行。
- PowerShell 建置/測試腳本 PS5.1/PS7 AST、參數、非零退出已檢查；Inno Setup 6.7.1 隔離 fixture compile PASS，Authenticode NotSigned；完整最新產品包及乾淨安裝未執行。

最新 ABI2 全套 Build/CTest、self-test/10k、UI、publish/installer 成果需綁定同版本證據。商用 gate 未通過；無商用 Inno 授權確認、未執行 8h/24h、百萬筆、乾淨 OS、actual Designer/user onboarding、實機及客戶驗收。詳 [TEST_MATRIX](../qa/TEST_MATRIX.md)。
