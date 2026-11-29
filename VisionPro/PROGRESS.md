# 2026-11-29 開發進度

現行原始碼：ABI 2、HEAD `b48fa91e`、離線 file/folder metadata 與 replay、棋盤校正管理/去畸變預覽、Modbus localhost 模擬、工件邊界 pause/resume、XML/TXT/CSV 檔案儲存、History ZIP 還原、品質 CSV 及 TXT Log 搜尋、Designer UI、帳號授權、統一建置與 unsigned DEVELOPMENT 安裝腳本。這些程式能力不等同整體商用驗收 PASS。

## 續作同版本證據（HEAD 71e5e15b6b 之後的本機 commit，提交前工作樹）

2026-11-29 續作新增：Recipe 校正綁定與公制換算、SPC 規格 XML 與輸入 UI、稽核僅附加雜湊鏈、全資料根備份/還原/保留清理/自動備份、儲存容量防護、歷史串流分頁、原生圓/線邊緣取樣原語、對話框工作區尺寸策略。詳 [開發進度](docs/development/PROGRESS.md)、[效能](docs/qa/BENCHMARK.md)。

- Build + CTest 3/3 + self-test 37/0：`dist/build-20261129-191254-438-539e043d`
- 短回歸 37/0：`.build/evidence/test-20261129-191039-793-c75ff8ed`
- UI smoke 183 PASS、DPI=96：`.build/evidence/ui-20261129-191724-721-e9babdf5`
- 10k framework-dependent：37/0、10000 persisted、0 mismatch、168.8 s：`.build/evidence/benchmark-20261129-191330-438-74f1356a`
- 百萬筆：功能 18/0、無預算、於隔離副本執行：`.build/evidence/scale-test-20261129-170419-219-6a94ca44/scale-report.txt`
- publish、installer：續作後未重跑（NOT_RUN）

`scripts/build.ps1` 為本輪新建（提交須 `git add -f`）；`build-lock.json` 的 cmake/ninja pin 改為本機實際的 `4.3.1-msvc1`/`1.13.2`。

## 前一輪 ABI2 同版本證據（HEAD b48fa91e，詳 [BENCHMARK](docs/qa/BENCHMARK.md)）

- Build + CTest 3/3 + self-test 29/0：`.build/evidence/build-20261129-140442-124-0a4d0484`
- UI smoke 23 PASS、DPI=96：`.build/evidence/ui-20261129-140610-890-7b0bfdd6`
- 10k framework-dependent：29/0、10000 persisted、0 mismatch、448.9 s：`.build/evidence/benchmark-20261129-140652-671-a1dc3ddc`
- 10k self-contained 發行包：29/0、0 mismatch、374.3 s；304 檔案 manifest、CycloneDX 1.5 SBOM：`dist/publish-20261129-141609-101-4fc21909`
- 完整產品 installer 編譯 PASS（首次真實 payload）、NotSigned、39.8 MB：`dist/installer/installer-development-20261129-142437-964-582385c8`

歷史 `abi2-full-regression.txt` 間歇 FAIL（Journal rename 暫時鎖）已修正並經 3 輪回歸 PASS；原報告保留。上述證據文件已推送至自有 fork `jamesliu69/opencv` 的 `codex/visionpro-aoi`（commit `23219a9ad0`）。

## 已有歷史證據

ABI 1 檔案儲存修正版：`.build/evidence/final-10000-retry-verification.txt`，PASS=24 / FAIL=0，10,000 筆 persisted、mismatch=0，489.526 s，mean=48.921 ms，p95=96.638 ms，p99=166.723 ms，max=655.063 ms，peak RSS=101109760 bytes。64×64 PNG、2 工具、原圖保存、無疊圖；初次 `final-10000-verification.txt` PASS=22 / FAIL=1 保留，不抹除失敗。舊 `integration-10000.txt` 為更早基線，不作現行證據。

`.build/evidence/current-ui.txt` 為先前 UI smoke，驗證 1366×768/1920×1080 三頁切換、F11/Esc、四個 dialog 初始化、DPI 96；已被上方 ABI2 UI 報告取代，保留作歷史。Inno Setup 6.7.1 隔離文字 fixture compile PASS、NotSigned，已由完整產品 installer 編譯取代。

商用 gate 尚未通過（實機、8h/24h〔續作依指示略過〕、clean OS、actual Designer、user onboarding、Inno 商用授權、乾淨 Windows 安裝）；百萬筆已量測但無預算、待決策。詳 [開發進度](docs/development/PROGRESS.md)、[測試矩陣](docs/qa/TEST_MATRIX.md)、[效能](docs/qa/BENCHMARK.md)。
