# VisionPro 開發進度（2026-11-30）

最終整合回歸：`.build/evidence/merge-verified-selftest-20261130-025848.txt` 80 PASS/0 FAIL，100 persisted/0 mismatch（與 UI smoke 並行，mean 70.787 ms、P95 251.369 ms）。最後 production UI 修正後，僅測試 fixture 參考區尺寸修正，`.build/tool-editor-roi-layout-final-20261130/build.log` 0 warning/0 error，`ui-smoke.txt` exit 0、163 PASS/0 FAIL、DPI 96。原生 CTest 13/13。舊 build 的 EXE 鎖定失敗、舊 ROI UI 失敗和 78/1 報告保留。未執行實機、實際 VS Designer、全人工操作、乾淨 Windows 安裝及正式發行。

主 checkout：`D:\Repo\opencv\VisionPro`，ABI2 開發中 Alpha。現行整合起點為 `f6ffbf8130`，既有 MERGE_HEAD 為 `aee119ed00`；工作樹狀態以 Git 為準。只在本機完成整合及驗證；origin `jamesliu69/opencv` 已確認為 PUBLIC，私有隔離與正式發行仍 BLOCKED。

## 2026-11-30 整合驗證

合併兩側 Recipe 校正、ROI、DAG、SPC、歷史、稽核與安全儲存，維持原始資料完整性。新增 OPC UA localhost 及多相機離線群組的整體回歸入口。首次整合 Release 0 warning/0 error、原生 CTest 13/13；`.build/evidence/merge-resume-selftest-20261130-024702.txt` 78 PASS/1 FAIL，失敗原因為舊直刪影像測試預期與現行無損封存契約衝突。該報告明確記錄 benchmark NOT RUN；不得視為整體放行。後續版本須以新報告為準。

現有功能、驗收證據及邊界以 [完整需求矩陣](docs/development/REQUIREMENTS_MATRIX.md)、[TASKS](docs/development/TASKS.md)、[TEST_MATRIX](docs/qa/TEST_MATRIX.md)、[BENCHMARK](docs/qa/BENCHMARK.md) 為準。原生 OpenCV、固定 Designer、XML/TXT/CSV、DAG、幾何 ROI、校正、傳統 AOI、ONNX CPU、工業文字、歷史重檢、品質管理、完整資料根備份和本機通訊皆已有實作；不同模組的已驗證範圍及限制見矩陣。

## 續作同版本證據（HEAD 71e5e15b6b 之後的本機 commit，提交前工作樹）

2026-11-29 續作新增：Recipe 校正綁定與公制換算、SPC 規格 XML 與輸入 UI、稽核僅附加雜湊鏈、全資料根備份/還原/保留清理/自動備份、儲存容量防護、歷史串流分頁、原生圓/線邊緣取樣原語、對話框工作區尺寸策略。詳 [開發進度](docs/development/PROGRESS.md)、[效能](docs/qa/BENCHMARK.md)。

- Build + CTest 3/3 + self-test 37/0：`dist/build-20261129-191254-438-539e043d`
- 短回歸 37/0：`.build/evidence/test-20261129-191039-793-c75ff8ed`
- UI smoke 183 PASS、DPI=96：`.build/evidence/ui-20261129-191724-721-e9babdf5`
- 10k framework-dependent：37/0、10000 persisted、0 mismatch、168.8 s：`.build/evidence/benchmark-20261129-191330-438-74f1356a`
- 百萬筆：功能 18/0、無預算、於隔離副本執行：`.build/evidence/scale-test-20261129-170419-219-6a94ca44/scale-report.txt`
- publish、installer：續作後未重跑（NOT_RUN）

`scripts/build.ps1` 為本輪新建（提交須 `git add -f`）；`build-lock.json` 的 cmake/ninja pin 維持 Kitware 版 `4.3.1`/`1.13.0.git.kitware.jobserver-pipe-1`，`build-windows.ps1` 會自動把 `.build/tool-cache` 的釘選工具加入 PATH。

## 前一輪 ABI2 同版本證據（HEAD b48fa91e，詳 [BENCHMARK](docs/qa/BENCHMARK.md)）

## 最新已收取的報告

- Native：`.build/composite-native/ctest.log`，12/12。
- Managed：`.build/evidence/feature-expansion-regression-12.txt`，66 PASS/0 FAIL、100 筆 persisted、0 mismatch；Build-15 有一個 nullable warning，後續已修正，需新報告確認。
- UI：`.build/evidence/feature-expansion-ui-08.txt`，54 PASS、96 DPI；此為複合量測整合時的版本，不代表後續新增 UI 已驗收。
- 相位／ECC 原生專項 CTest 與 P/Invoke 已 PASS；後續完整整合與其他新工具證據以最新測試矩陣為準。

先前 ABI1 10k 初次 FAIL 及修正版 24/0、較早 ABI2 b48fa91e 10k×2 及 DEVELOPMENT installer 編譯保留於 BENCHMARK。不得當成當前擴充工作樹的發行驗證。

## 商用 gate

仍未放行。實體設備、光學／標準件／客戶真值、百萬筆、實際 VS Designer、使用者獨立操作、乾淨 Windows、商用授權、簽章及商標須另行驗收。依最新指令，不以固定長測延誤功能開發，也不把未執行的長期穩定性標為通過。

`.build/evidence/current-ui.txt` 為先前 UI smoke，驗證 1366×768/1920×1080 三頁切換、F11/Esc、四個 dialog 初始化、DPI 96；已被上方 ABI2 UI 報告取代，保留作歷史。Inno Setup 6.7.1 隔離文字 fixture compile PASS、NotSigned，已由完整產品 installer 編譯取代。

商用 gate 尚未通過（實機、8h/24h〔續作依指示略過〕、clean OS、actual Designer、user onboarding、Inno 商用授權、乾淨 Windows 安裝）；百萬筆已量測但無預算、待決策。詳 [開發進度](docs/development/PROGRESS.md)、[測試矩陣](docs/qa/TEST_MATRIX.md)、[效能](docs/qa/BENCHMARK.md)。
