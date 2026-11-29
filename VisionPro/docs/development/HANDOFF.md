# 開發續作交接（2026-11-29）

專案：`D:\Repo\opencv\VisionPro`；主 Git checkout 在外層 opencv。先查 `git status --short`、`git rev-parse HEAD`、當前程式與外層 `todo.md`（36 節），避免重做及覆蓋其他未提交修改。不自動 reset/clean、commit/push/merge，禁止向官方上游推送。所有使用者資料留本機；禁止操作實體設備、安全 I/O 或正式資料刪除。

現行 .NET10 x64/WinForms 固定 Designer/resx，OpenCV pinned source ABI2（build-lock.json），正式儲存僅 XML/TXT/CSV、影像及 ZIP。不要導入資料庫或 C# OpenCV wrapper。拒絕舊 layout，無隱式遷移。

## 續作與驗證

以 [需求矩陣](REQUIREMENTS_MATRIX.md) 對照原始規格及現有實作；未完成/未驗證項目不得標 PASS。優先完成可在離線真值、localhost 模擬或隔離資料測試的能力。

```powershell
Set-Location D:\Repo\opencv\VisionPro
git status --short
git rev-parse HEAD
.\scripts\build.ps1 -Cycles 100
.\scripts\verify-ui.ps1
```

需使用符合 OpenCV pin 的 cache。若單獨 dotnet build，明確傳入本輪對應的 Native DLL `/p:NativeBridgePath=...`，並使用 scripts/common.ps1 的驗證流程。每個新 Native 變更重建 Native 及跑完整 CTest。Managed self-test 驗證真值/失敗路徑、配方 XML/XSD、Runtime/結果；固定 UI smoke 獨立驗證。不要因初次失敗而覆寫報告。最新報告路徑：[TEST_MATRIX](../qa/TEST_MATRIX.md)，效能及歷史報告：[BENCHMARK](../qa/BENCHMARK.md)。ABI1 歷史 10k 不能作為 ABI2 證據。

使用者最新指令：不自行開固定 8h/24h 長測；只用必要短測驗證功能。發行前若另獲授權，使用明確週期參數產 DEVELOPMENT unsigned 包、對應 manifest/SBOM/Notices；Inno 6.7.1 現行安裝器非商用授權提示未解決。商業包發行、實際安裝、實體相機/PLC/MES/設備動作、正式資料清除及外部傳輸需要明確授權。

外部阻擋：實機及 SDK、標準件/客戶樣本與量測系統分析、實際新手驗收、實際 Visual Studio Designer、百萬筆、隔離乾淨 Windows、簽章、商用授權/商標。完整最新短回歸後仍不能宣稱已達商業正式發行。
