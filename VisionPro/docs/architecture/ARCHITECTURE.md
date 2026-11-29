# 現行架構

現況來源：`src/Vision.App`、`Native/CMakeLists.txt`、`VisionPro.sln`。C# 採單一 WinForms 應用程式內的模組化目錄，沒有宣稱已拆為多個獨立組件。

```mermaid
flowchart TD
    UI["MainForm / ToolEditor / QuickSetupWizard"] --> R["RecipeRepository / RecipeXml"]
    UI --> RT["Runtime"]
    UI --> S["ResultRepository"]
    UI --> SEC["SecurityStore / LicensePolicy"]
    UI --> TCP["TCP / Modbus localhost simulators"]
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
    S --> Q["QualityStatistics"]
    RT --> LOG["AppLog / Serilog"]
```

| 模組 | 責任及現行界面 |
|---|---|
| Core/Models.cs | Recipe、工具、ROI、量測、InspectionRecord、狀態 enum |
| UI/ | 固定 Designer Form、ImageCanvas 自訂繪製；工程、離線生產、History、品質匯出、Log、帳號、校正、TCP/Modbus 模擬 |
| Recipe/ | XML 編碼、草稿、不可變發布、雜湊驗證、匯入匯出、還原草稿 |
| Runtime/ | 單工件狀態門控、pause/resume 工件邊界、取消與逾時、Frame correlation、持久化、Faulted/Recovering；並非多工件 Queue |
| Tools/ | ToolExecutor 共用執行、SampleTrainer 規則式門檻搜尋與獨立驗證 |
| Imaging/ + Native/ | C ABI v2、原生 OpenCV、P/Invoke/SafeHandle、實際解碼 metadata、有限 file/folder replay、原圖 snapshot；顯示與演算法分離 |
| Calibration/ | 棋盤角點/內參求解、不可變 XML 版本、RMS/有效期與同尺寸 8-bit 去畸變；尚未綁入正式量測座標 |
| Storage/ | 檔案提交、索引、篩選、健康檢查、CSV/ZIP、Serilog |
| Communication/ | 本機 TCP JSON newline framing、RequestId、XML journal、去重/ACK；Modbus localhost MBAP/0x03/0x06/0x10、序號/ACK；非實機 driver |
| Security/ | 本機 XML 帳號、角色、稽核、P-256 簽章 XML 授權與功能 gate |
| Reporting/ | 由已篩選正式結果重算日良率、Pareto、量測與 capability、CSV；整體驗收 PENDING |

流程：UI 或本機模擬請求 → 檢查權限/授權與發布快照 → 取入本工件影像 → 工具依序執行 → 綜合判定 → 正式結果/影像持久化 → 回傳並允許下一工件。原生不可取消呼叫只在呼叫邊界協作取消，非硬即時中斷。Faulted 需健康檢查後復原，不允許將失敗寫入轉為 OK。

部署：.NET SDK 11.0.100、target net10.0-windows、win-x64，實際執行 runtime 由 build-lock 鎖定 10.0.15。OpenCV 原生源碼鎖定 b38a5ae71e482a33c288d66edd2a41945cb4ece4；build script 檢查來源與組態。Native ABI 2 與最新整體測試證據待主代理確認。完整記錄見 [DECISIONS](DECISIONS.md)、[STORAGE_FORMAT](STORAGE_FORMAT.md)。
