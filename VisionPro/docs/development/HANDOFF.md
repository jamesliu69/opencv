# 開發續作交接（2026-11-29）

主 checkout `D:\Repo\opencv\VisionPro`；工作分支/HEAD/隔離狀態以即時 git status、git rev-parse 為準。ABI 2 工作已提交為本機 commit `b48fa91e8c37902b796af163349e1a65600a5ef2`（分支 `codex/visionpro-aoi`）；本輪證據文件已提交並推送至自有 fork `jamesliu69/opencv` 同名分支（commit `23219a9ad0`，推送前已核對 `origin` 唯一 push URL，無遠端指向 `opencv/opencv`）。若後續有未提交變更，禁止 reset/clean/覆蓋。外層 Git 與商用私有隔離由主代理處理。禁止 push 至官方 opencv/opencv。

現行原始碼鎖定 native ABI 2（build-lock.json），OpenCV source pin b38a5ae71e482a33c288d66edd2a41945cb4ece4。已見 file/folder 取像 metadata、棋盤校正、Modbus localhost、pause boundary、結果 ZIP 還原、品質 CSV、TXT Log、installer。

## 最新同版本證據（HEAD b48fa91e）

HANDOFF 全序列已於同一工作樹執行完畢，全部 exit 0；詳 [BENCHMARK](../qa/BENCHMARK.md) 與 [TEST_MATRIX](../qa/TEST_MATRIX.md)。

| 步驟 | 證據目錄 |
|---|---|
| build.ps1 -Cycles 100（含 CTest） | `.build/evidence/build-20261129-140442-124-0a4d0484` |
| verify-ui.ps1 | `.build/evidence/ui-20261129-140610-890-7b0bfdd6` |
| benchmark.ps1 -Cycles 10000 | `.build/evidence/benchmark-20261129-140652-671-a1dc3ddc` |
| publish.ps1 | `dist/publish-20261129-141609-101-4fc21909` |
| installer.ps1 | `dist/installer/installer-development-20261129-142437-964-582385c8` |

保留兩份 ABI1 原始報告：`.build/evidence/final-10000-verification.txt`（初次 PASS22/FAIL1）及 `final-10000-retry-verification.txt`（ABI1 檔案儲存修正版 PASS24/FAIL0）。保留 ABI2 間歇失敗 `abi2-full-regression.txt`（PASS27/FAIL1，已修正）。不可覆寫或改標。詳細數字見 [BENCHMARK](../qa/BENCHMARK.md)。

## 續作順序（原始碼有變更時全部重跑）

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

本機實測耗時：build ≈ 1 min、UI ≈ 10 s、10k ≈ 7.5 min、publish（含 10k）≈ 8 min、installer ≈ 1 min。

確認 exe/native DLL 來自本輪相符建置，不從舊 dist 猜測；若 cache 不符合 pin，停止並記錄原因。每次保存新 timestamp 目錄、build.log、ctest.log/xml、verification.txt、UI report/screenshots、SHA-256、工作版本與環境。先確認最新短回歸再跑 10k；長測、實機、實際安裝需適當隔離及授權。8h/24h、百萬筆見 [BENCHMARK](../qa/BENCHMARK.md)。Inno 6.7.1 明示 Non-commercial use only，商業授權/實際安裝/簽章 gate 未通過。

## 尚未執行（接手者優先序）

1. 8h soak（`.\scripts\soak-test.ps1 -Seconds 28800`）— 需隔離資料根、確認磁碟容量；通過後再 24h。
2. 實際安裝/升級/卸載於隔離 Windows（VM），確認 ProgramData 客戶資料不被覆寫。
3. 實際 VS Designer 開啟每個 Form 並編輯/保存；多螢幕 DPI。
4. 百萬筆 Query/Count/Export 獨立 fixture。
5. 功能缺口：SPC 規格輸入 UI（K08）、校正綁定 Recipe/世界座標（K13）、全資料根備份/保留政策（K06）。
6. BLOCKED 需外部條件：實機相機/PLC/MES、Inno 商用授權、正式簽章、客戶驗收。
