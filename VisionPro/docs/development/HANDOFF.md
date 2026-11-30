# 開發續作交接（2026-11-30）

最終整合回歸：`.build/evidence/merge-verified-selftest-20261130-025848.txt` 80 PASS/0 FAIL，100 persisted/0 mismatch（與 UI smoke 並行，mean 70.787 ms、P95 251.369 ms）。最後 production UI 修正後，僅測試 fixture 參考區尺寸修正，`.build/tool-editor-roi-layout-final-20261130/build.log` 0 warning/0 error，`ui-smoke.txt` exit 0、163 PASS/0 FAIL、DPI 96。原生 CTest 13/13。舊 build 的 EXE 鎖定失敗、舊 ROI UI 失敗和 78/1 報告保留。未執行實機、實際 VS Designer、全人工操作、乾淨 Windows 安裝及正式發行。

專案：`D:\Repo\opencv\VisionPro`；主 Git checkout 在外層 opencv。先查 `git status --short`、`git rev-parse HEAD`、當前程式與外層 `todo.md`（36 節），避免重做及覆蓋其他未提交修改。不自動 reset/clean、commit/push/merge，禁止向官方上游推送。所有使用者資料留本機；禁止操作實體設備、安全 I/O 或正式資料刪除。

現行主 checkout `D:\Repo\opencv\VisionPro`（外層 OpenCV Git，無巢狀 .git）；工作分支/HEAD/隔離狀態以即時 git status、git rev-parse 為準。ABI 2 工作已提交為本機 commit `b48fa91e8c37902b796af163349e1a65600a5ef2`（分支 `codex/visionpro-aoi`）；該輪證據文件已提交並推送至自有 fork `jamesliu69/opencv` 同名分支（commit `23219a9ad0`，推送前已核對 `origin` 唯一 push URL，無遠端指向 `opencv/opencv`）。2026-11-29 續作（HEAD `71e5e15b6b` 之後）已提交為本機 commit，**未推送**。若後續有未提交變更，禁止 reset/clean/覆蓋。外層 Git 與商用私有隔離由主代理處理。禁止 push 至官方 opencv/opencv。

`scripts/build.ps1` 於續作之前從未存在（舊文件引用的 `build-20261129-140442-124-0a4d0484` 無法由該腳本重現，且該目錄位於前一個 checkout），續作依 `publish.ps1` 形式新建為 `build-windows.ps1 -Mode Build` 的薄包裝。上層 OpenCV `.gitignore` 的 `build*` 規則會忽略它，提交須 `git add -f scripts/build.ps1`。`build-lock.json` 的 cmake/ninja pin **維持** Kitware 獨立版 `4.3.1`/`1.13.0.git.kitware.jobserver-pipe-1`，其餘 pin 不變；對應的二進位位於 `.build/tool-cache/cmake-4.3.1/extract/cmake-4.3.1-windows-x86_64/bin` 與 `.build/tool-cache/ninja-src`，現有 `.build/opencv`、`.build/native` 快取亦由該版 CMake 產生。**勿改用 VS 2026 內附版**（`4.3.1-msvc1`、`1.13.2`）：版號與 pin 不符，腳本會在 CMake 檢查即停止，且與現有快取的工具鏈不一致。cmake/ninja 預設不在 PATH；`build-windows.ps1` 會在 PATH 上找不到符合 pin 的工具時自動把上述兩個 tool-cache 目錄加入本次工作階段 PATH，無須手動設定。

現行 .NET10 x64/WinForms 固定 Designer/resx，OpenCV pinned source ABI2（build-lock.json），正式儲存僅 XML/TXT/CSV、影像及 ZIP。不要導入資料庫或 C# OpenCV wrapper。拒絕舊 layout，無隱式遷移。

## 2026-11-30 合併收尾

現行 merge 整合兩側 `f6ffbf8130`、`aee119ed00` 的功能。原先 36 檔文字衝突已完成語意整合；最新 Git 狀態與 commit 以實際 `git status`、`git rev-parse HEAD` 為準。origin `jamesliu69/opencv` 為 PUBLIC，未推送；禁止將商業專有資料公開。校正參照、自含配方資源、DAG、多 ROI、SPC、OPC UA localhost、多相機離線群組、完整備份及稽核均有整合測試。保留原圖/CSV 無損封存，移除重複直刪影像及舊備份排程。歷史 pruned 無圖時只可回顧；有原圖仍須驗 hash。

首次回歸 78/1（舊直刪影像契約）保留；後續 `.build/evidence/merge-isolated-selftest-20261130-025511.txt` 為 80/0、100 persisted、0 mismatch。首次 UI smoke `.build/evidence/merge-final-ui-20261130-025340.txt` 於 1366×728 ROI 操作列失敗，修復後依 `.build/tool-editor-roi-layout-20261130/` 最新報告驗證。不覆寫舊失敗，不以開發短測宣稱商用放行。

## 續作與驗證

以 [需求矩陣](REQUIREMENTS_MATRIX.md) 對照原始規格及現有實作；未完成/未驗證項目不得標 PASS。優先完成可在離線真值、localhost 模擬或隔離資料測試的能力。

## 續作同版本證據（HEAD 71e5e15b6b 之後的本機 commit）

同一工作樹依序實際執行，全部 exit 0；詳 [BENCHMARK](../qa/BENCHMARK.md) 與 [TEST_MATRIX](../qa/TEST_MATRIX.md)。自我測試 37 項；每工具多 ROI 與對話框放大上限加入後為 38 項（表內第二組 test/verify-ui）。publish/installer 於續作後未重跑。

| 步驟 | 證據目錄 |
|---|---|
| build.ps1 -Cycles 100（含 CTest 3/3） | `dist/build-20261129-191254-438-539e043d`（基線：`dist/build-20261129-160600-261-dca71fee`，29/0） |
| test.ps1 -Cycles 100 | `.build/evidence/test-20261129-191039-793-c75ff8ed` |
| verify-ui.ps1 | `.build/evidence/ui-20261129-191724-721-e9babdf5`（183 PASS、DPI=96） |
| benchmark.ps1 -Cycles 10000 | `.build/evidence/benchmark-20261129-191330-438-74f1356a`（37/0、0 mismatch、168.8 s） |
| scale-test.ps1 -Rows 1000000 | `.build/evidence/scale-test-20261129-170419-219-6a94ca44/scale-report.txt`（功能 18/0；隔離副本；無預算） |
| 多 ROI 與對話框放大上限後：test.ps1 -Cycles 100 | `.build/evidence/test-20261129-205844-358-bb0352ec`（38/0；UI 追修後重跑） |
| 多 ROI 與對話框放大上限後：verify-ui.ps1 | `.build/evidence/ui-20261129-205917-170-bcef8ac8`（218 PASS、DPI=96；UI 追修後重跑） |
| publish.ps1、installer.ps1 | 續作後未重跑（NOT_RUN） |

續作期間的失敗證據保留於 `.build/evidence/`（如 `integrate-K08-K07` 的稽核檔首次建立被拒、各 lane 的 `*-first-fail.txt`、K13 的 `self-test-metric-hang.txt`），不改標、不刪除。

## 前一輪同版本證據（HEAD b48fa91e）

HANDOFF 全序列已於同一工作樹執行完畢，全部 exit 0；詳 [BENCHMARK](../qa/BENCHMARK.md) 與 [TEST_MATRIX](../qa/TEST_MATRIX.md)。以下目錄位於前一個 checkout，本機不存在，保留為歷史記錄。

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
Set-Location D:\Github\opencv\VisionPro
git status --short
git rev-parse HEAD
# cmake/ninja 預設不在 PATH：build-windows.ps1 會自動加入 .build/tool-cache 的釘選版本
.\scripts\build.ps1 -Cycles 100
.\scripts\verify-ui.ps1
```

需使用符合 OpenCV pin 的 cache。若單獨 dotnet build，明確傳入本輪對應的 Native DLL `/p:NativeBridgePath=...`，並使用 scripts/common.ps1 的驗證流程。每個新 Native 變更重建 Native 及跑完整 CTest。Managed self-test 驗證真值/失敗路徑、配方 XML/XSD、Runtime/結果；固定 UI smoke 獨立驗證。不要因初次失敗而覆寫報告。最新報告路徑：[TEST_MATRIX](../qa/TEST_MATRIX.md)，效能及歷史報告：[BENCHMARK](../qa/BENCHMARK.md)。ABI1 歷史 10k 不能作為 ABI2 證據。

.\scripts\test.ps1 -Cycles 100
.\scripts\verify-ui.ps1
.\scripts\benchmark.ps1 -Cycles 10000
$zip = .\scripts\publish.ps1
.\scripts\installer.ps1 -PublishDirectory (Join-Path (Split-Path -Parent $zip) 'VisionPro')
```

本機實測耗時：build ≈ 1.7 min（已建好 OpenCV 快取）、UI ≈ 10 s、10k ≈ 2.8 min、publish（含 10k）、installer 以前一輪估 ≈ 8＋1 min。

使用者最新指令：不自行開固定 8h/24h 長測；只用必要短測驗證功能。發行前若另獲授權，使用明確週期參數產 DEVELOPMENT unsigned 包、對應 manifest/SBOM/Notices；Inno 6.7.1 現行安裝器非商用授權提示未解決。商業包發行、實際安裝、實體相機/PLC/MES/設備動作、正式資料清除及外部傳輸需要明確授權。

外部阻擋：實機及 SDK、標準件/客戶樣本與量測系統分析、實際新手驗收、實際 Visual Studio Designer、百萬筆、隔離乾淨 Windows、簽章、商用授權/商標。完整最新短回歸後仍不能宣稱已達商業正式發行。

## 尚未執行（接手者優先序）

1. 8h soak（`.\scripts\soak-test.ps1 -Seconds 28800`）— 2026-11-29 續作依指示略過；需隔離資料根、確認磁碟容量；通過後再 24h。
2. publish 與 installer 於續作後重跑（`publish.ps1` 含 self-contained 10k 與 SBOM；`installer.ps1`）。
3. 實際安裝/升級/卸載於隔離 Windows（VM），確認 ProgramData 客戶資料不被覆寫。
4. 實際 VS Designer 開啟每個 Form 並編輯/保存；多螢幕 DPI；螢幕閱讀器。
5. 稽核檔權限：以標準使用者實測僅附加（需第二個 Windows 帳號）；ACL 還原失敗路徑需提升權限才能重現。
6. 百萬筆於合併後主樹重跑（本輪僅於隔離副本執行一次，約 70 分鐘、約 16 GB）。
7. 功能缺口（下一批）：每工具多 ROI 已完成（AND 語意；Caliper 與模板定位不支援，ROI 僅矩形）。接續順序：Geometry 工具整合（原生圓/線邊緣取樣與擬合原語已具備）→ 名義值/上下限/公差 → 非矩形 ROI/排除區域/Undo-Redo → 條件分支/平行/DAG、多相機。OCR 與一維條碼函式庫選型屬依賴與商業決策，需負責人授權。
8. BLOCKED 需外部條件：實機相機/PLC/MES、Inno 商用授權、正式簽章與公鑰、客戶 License 流程、私有 Git 隔離、新手 10 分鐘驗收、客戶驗收。
9. 待產品決策（目前為工程預設，程式內已註記）：整筆檢測紀錄清除須依正式授權與保護條件；原圖及 CSV 採無損封存，禁止直接裁切；百萬筆效能預算與每日索引（儲存 Layout 升級）；儲存容量門檻 5 GiB 預警／1 GiB 不足；公制尺度合理邊界（1e-9–1e3 mm/px）；稽核壓縮目前僅由管理員在維護視窗手動觸發。
