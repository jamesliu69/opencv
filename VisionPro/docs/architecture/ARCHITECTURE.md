# 現行架構

現況來源：`src/Vision.App`、`Native/CMakeLists.txt`、`VisionPro.sln`。C# 採單一 WinForms 應用程式內的模組化目錄，沒有宣稱已拆為多個獨立組件。

```mermaid
flowchart TD
    UI["MainForm / ToolEditor / QuickSetupWizard"] --> R["RecipeRepository / RecipeXml"]
    UI --> RT["Runtime"]
    UI --> S["ResultRepository"]
    UI --> SEC["SecurityStore / LicensePolicy"]
    UI --> TCP["TCP / Modbus / OPC UA localhost simulators"]
    TCP --> J["InspectionRequestJournal"]
    TCP --> RT
    RT --> I["IImageSource / File / FolderReplay"]
    I --> DLL
    UI --> C["CalibrationRepository / NativeCalibration"]
    C --> DLL
    RT --> T["ToolExecutor"]
    T --> N["NativeInspector / NativeQualityCodes / NativeMeasurementTools"]
    N --> DLL["VisionPro.Native.dll / OpenCV"]
    RT --> S
    S --> F["XML / TXT / CSV / 影像"]
    S --> A["ResultArchive / ZIP"]
    S --> DM["DataRootBackup / AutoBackupCoordinator / ArtifactRetention"]
    S --> Q["QualityStatistics"]
    Q --> CS["CapabilitySpecificationStore"]
    RT --> LOG["AppLog / Serilog"]
```

| 模組 | 責任及現行界面 |
|---|---|
| Core/Models.cs | Recipe、工具、ROI、量測、InspectionRecord、狀態 enum |
| UI/ | 固定 Designer Form、ImageCanvas 自訂繪製；工程、離線生產、History、品質報告與 SPC 規格、資料維護、Log、帳號、校正、TCP/Modbus 模擬 |
| Recipe/ | XML 編碼、草稿、不可變發布、雜湊驗證、匯入匯出、還原草稿 |
| Runtime/ | 單工件狀態門控、pause/resume 工件邊界、取消與逾時、Frame correlation、持久化、Faulted/Recovering；並非多工件 Queue |
| Tools/ | ToolExecutor 共用執行（多 ROI 逐區執行後彙總為單一結果，AND 語意；Findings 與疊圖為全影像座標）、SampleTrainer 規則式門檻搜尋與獨立驗證（經同一 ToolExecutor 路徑） |
| Imaging/ + Native/ | C ABI v2、原生 OpenCV、P/Invoke/SafeHandle、實際解碼 metadata、有限 file/folder replay、原圖 snapshot；顯示與演算法分離 |
| Calibration/ | 棋盤角點/內參求解、不可變 XML 版本（可附公制尺度與夾具原點）、RMS/有效期、同尺寸 8-bit 去畸變；Recipe 以版本參照綁定，Runtime 對金樣本與候選先去畸變（CalibrationBinding） |
| Storage/ | 檔案提交、索引、篩選、健康檢查、CSV/ZIP、Serilog；資料維護（全資料根 ZIP 備份/驗證/新目錄還原、每日自動備份排程、滾動 Log 清理）與原圖/CSV 無損封存（既有 pruned 歷史明確標記） |
| Communication/ | 本機 TCP JSON newline framing、RequestId、XML journal、去重/ACK；Modbus localhost MBAP/0x03/0x06/0x10、序號/ACK；Serial 模擬與 OPC UA localhost 持久化交握；非實機 driver |
| Security/ | 本機 XML 帳號、角色、僅附加雜湊鏈稽核檔（AuditLog）與完整性檢查、P-256 簽章 XML 授權與功能 gate |
| Reporting/ | 由已篩選正式結果重算日良率、Pareto、量測與 capability、CSV；SPC 規格 XML 存放與主從式輸入（CapabilitySpecificationStore）；整體驗收 PENDING |

流程：UI 或本機模擬請求 → 檢查權限/授權與發布快照 → 檢查儲存容量（不足門檻時不取像並回 ERROR）→ 取入本工件影像 → 依配方綁定校正對金樣本與候選去畸變 → 工具依序執行 → 綜合判定（取像後容量不足不採計 OK）→ 正式結果/影像持久化 → 回傳並允許下一工件。原生不可取消呼叫只在呼叫邊界協作取消，非硬即時中斷。Faulted 需健康檢查後復原，不允許將失敗寫入轉為 OK。

部署：.NET SDK 11.0.100、target net10.0-windows、win-x64，實際執行 runtime 由 build-lock 鎖定 10.0.15。OpenCV 原生源碼鎖定 b38a5ae71e482a33c288d66edd2a41945cb4ece4；build script 檢查來源與組態。Native ABI 2 與最新整體測試證據待主代理確認。完整記錄見 [DECISIONS](DECISIONS.md)、[STORAGE_FORMAT](STORAGE_FORMAT.md)。
