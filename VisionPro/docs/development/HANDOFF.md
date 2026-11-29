# 開發續作交接（2026-11-29）

主 checkout `D:\Repo\opencv\VisionPro`；工作分支/HEAD/隔離狀態以即時 git status、git rev-parse 為準。未提交變更多，禁止 reset/clean/覆蓋。外層 Git 與商用私有隔離由主代理處理。本輪文件工作不改外層 Git、不 commit/push。

現行原始碼鎖定 native ABI 2（build-lock.json），OpenCV source pin b38a5ae71e482a33c288d66edd2a41945cb4ece4。已見 file/folder 取像 metadata、棋盤校正、Modbus localhost、pause boundary、結果 ZIP 還原、品質 CSV、TXT Log、installer；最新 ABI2 完整證據待主代理追加。

保留兩份原始報告：`.build/evidence/final-10000-verification.txt`（初次 PASS22/FAIL1）及 `final-10000-retry-verification.txt`（ABI1 檔案儲存修正版 PASS24/FAIL0、persisted10000、mismatch0、489.526s）。不可覆寫或改標為 ABI2。詳細數字見 [BENCHMARK](../qa/BENCHMARK.md)。

## 續作順序

```powershell
Set-Location D:\Repo\opencv\VisionPro
git status --short
git rev-parse HEAD
.\scripts\build.ps1 -Cycles 100
.\scripts\benchmark.ps1 -Cycles 10000
.\scripts\verify-ui.ps1
$zip = .\scripts\publish.ps1
.\scripts\installer.ps1 -PublishDirectory (Join-Path (Split-Path -Parent $zip) 'VisionPro')
```

確認 exe/native DLL 來自本輪相符建置，不從舊 dist 猜測；若 cache 不符合 pin，停止並記錄原因。每次保存新 timestamp 目錄、build.log、ctest.log/xml、verification.txt、UI report/screenshots、SHA-256、工作版本與環境。先確認最新短回歸再跑 10k；長測、實機、實際安裝需適當隔離及授權。8h/24h、百萬筆見 [BENCHMARK](../qa/BENCHMARK.md)。Inno 6.7.1 明示 Non-commercial use only，商業授權/實際安裝/簽章 gate 未通過。主代理補最後證據及 Git 隔離狀態。
