# 開發進度

2026-11-29，主 checkout 現行 ABI2 工作樹。根目錄 [PROGRESS](../../PROGRESS.md) 記錄最新批次及報告，[需求矩陣](REQUIREMENTS_MATRIX.md) 為逐節功能範圍，[TEST_MATRIX](../qa/TEST_MATRIX.md) 為驗收事實。

## 本輪實作

原生/Managed：ABI2 8/16-bit 影像及完整 Frame 關聯；原生像素探測與幾何遮罩；前處理、定位、Blob/輪廓、幾何/複合量測、條碼/OCR/OCV；相機內參與平面校正；ONNX CPU 分類、偵測、語意分割、異常及獨立評估。校正只在有效尺寸、影像平面、效期及校正域中使用。

Recipe/Runtime：版本與 SHA、資源自含 ZIP、草稿衝突、版本比較、取像規格、人工光源宣告、線性/DAG 有界平行、條件與閉合子流程展開、工件邊界暫停、故障與取消。設備通訊以實際 localhost 封包、持久化 Request/ACK/MES outbox 及故障測試為證據；實體設備未連線。

目前原始碼為 ABI 2（僅新增原生匯出，`nativeAbi` 維持 2）。2026-11-29 續作已完成並整合：Recipe 綁定校正版本（發布/載入 fail-closed、金樣本與候選皆去畸變、失效回 ERROR）、公制尺度與夾具原點（mm 與 px 並陳、非有限換算回 ERROR、合理邊界為工程預設待確認）、SPC 規格 XML 與主從式輸入 UI（上下限、量測條件、三確認旗標、子組由工程師指定）、稽核僅附加雜湊鏈 `Users.audit.log`（完整性驗證、DACL、v1→v2 遷移、管理員壓縮）、全資料根 ZIP 備份/清單驗證/新目錄還原/受控保留清理/每日自動備份、儲存容量不足不取像且不回報 OK、歷史串流分頁與匯出取消、原生放射/線帶邊緣取樣與圓/線擬合原語（尚未整合為 Recipe 工具）、每工具多 ROI（亮度/暗點/金樣本差異/影像品質/QR，AND 語意，單一 ROI 配方 XML 不變；Caliper 與模板定位不支援）、對話框依工作區尺寸縮放並以工作區為放大上限。Native/Imaging 既有實際影像 layout/metadata、有限檔案重播；Runtime 單工件/工件邊界 pause；ModbusLoopbackServer/Client 限定 localhost 協議與序號交握、持久化 journal。未接實際相機/PLC/MES。

Recipe XML/XSD、不可變發布、檔案交易/日 CSV、原圖與疊圖、SHA-256、pending recovery、結果 ZIP 備份/新目錄還原、品質統計/CSV、Serilog TXT 與 LogViewer、本機權限/稽核、離線授權、固定 Designer 表單均有原始碼。現行整合使用原圖及 CSV 無損封存；歷史 pruned 僅作既有狀態，不開放直接裁切。

## 續作同版本證據（HEAD 71e5e15b6b 之後的本機 commit，提交前工作樹）

同一工作樹依序實際執行，全部 exit 0；數字見 [BENCHMARK](../qa/BENCHMARK.md)，逐項見 [TEST_MATRIX](../qa/TEST_MATRIX.md)。舊證據目錄位於前一個 checkout，本機不存在；本輪證據均為新建。

- 基線 `.\scripts\build.ps1 -Cycles 100`（僅 build-lock pin 變更）→ `dist/build-20261129-160600-261-dca71fee`：0 warning/0 error、CTest 3/3、self-test 29/0
- `.\scripts\build.ps1 -Cycles 100` → `dist/build-20261129-191254-438-539e043d`：0 warning/0 error、CTest 3/3、self-test 37/0
- `.\scripts\test.ps1 -Cycles 100` → `.build/evidence/test-20261129-191039-793-c75ff8ed`：37/0
- `.\scripts\verify-ui.ps1` → `.build/evidence/ui-20261129-191724-721-e9babdf5`：183 PASS、DPI=96、27 張截圖
- `.\scripts\benchmark.ps1 -Cycles 10000` → `.build/evidence/benchmark-20261129-191330-438-74f1356a`：37/0、10000 persisted、0 mismatch、168.8 s
- `.\scripts\scale-test.ps1 -Rows 1000000` → `.build/evidence/scale-test-20261129-170419-219-6a94ca44/scale-report.txt`：功能 18/0（隔離副本；無預算）
- 每工具多 ROI 與對話框放大上限加入後：`.\scripts\test.ps1 -Cycles 100` → `.build/evidence/test-20261129-205844-358-bb0352ec`：38/0；`.\scripts\verify-ui.ps1` → `.build/evidence/ui-20261129-205917-170-bcef8ac8`：218 PASS、DPI=96（UI 追修後重跑：ROI 操作列於 1366×768 不必捲動、切換為 Caliper／模板定位時收斂為單一 ROI）
- 2026-12-02 審查修復（HEAD `d2e39ceacf` 之後）：安全稽核與帳號鎖定 → `.build/evidence/test-20261202-081705-221-93045c30`：81/0；`.build/evidence/ui-20261202-081752-376-ce24973d`：265 PASS。再加入紀錄 ErrorCode → `.build/evidence/test-20261202-082529-021-45a7e6f1`：82/0；`.build/evidence/ui-20261202-082615-292-f88f3b9b`：265 PASS、DPI=96。再加入儲存安全修復（Results junction、封存標記、還原上限、Application Log 摘要、清除日期檢查）→ `.build/evidence/test-20261202-085255-949-e6e0b5dc`：83/0；`.build/evidence/ui-20261202-085342-708-aca7ea31`：265 PASS、DPI=96。修復前的失敗證據保留於 `.build/evidence/S/security-first-fail.txt`、`.build/evidence/E/error-code-first-fail.txt` 與 `.build/evidence/D/test-first-fail-20261201T235927Z.txt`
- publish、installer：2026-12-02 合併後（HEAD d1815640f0）重跑 PASS——`dist/publish-20261202-085732-693-308b3e4e`（83/0、10000 persisted、0 mismatch、108.9 s、CTest 13/13）、`dist/installer/installer-development-20261202-090149-772-d21987e9`（Inno Setup 7.1.0 編譯 PASS、53.3 MB、未簽章；安裝/升級/卸載 NOT_RUN）

`scripts/build.ps1` 為本輪新建（之前文件引用的腳本從未存在）；上層 `.gitignore` 的 `build*` 會忽略它，提交須 `git add -f scripts/build.ps1`。

## 前一輪 ABI2 同版本證據（HEAD b48fa91e）

同一工作樹、同一 Native DLL 依序執行 HANDOFF 全序列，全部 exit 0；數據與 SHA-256 見 [BENCHMARK](../qa/BENCHMARK.md)，逐項見 [TEST_MATRIX](../qa/TEST_MATRIX.md)。以下目錄位於前一個 checkout，保留為歷史記錄。

UI/資料：固定 Designer/resx，工程、生產、品質及歷史模式，真實像素/疊圖/座標、ROI 編輯、報表、歷史重檢、完整資料根備份和隔離還原、容量 gate、Log 保留、受保護影像/CSV ZIP 封存、帳號與稽核。

## 歷史和驗證界線

保留 ABI1 初次 10k FAIL、ABI1 儲存修正版 24/0，較早 ABI2 b48fa91e 的 29/0、10k×2 與 installer 編譯；詳細證據在 [BENCHMARK](../qa/BENCHMARK.md)。最新工作樹僅依相符 Native DLL 的 build/短回歸和 UI 報告判定，不覆蓋失敗報告。無固定 8h/24h 強制 gate，長期穩定性/百萬筆/乾淨 Windows/實機/商用 gate 仍需實際驗收。

- ABI1 檔案儲存修正版 `.build/evidence/final-10000-retry-verification.txt`，PASS24/FAIL0，persisted10000、mismatched=0、489.526 s、mean 48.921、p95 96.638、p99 166.723 ms；原始報告同時標記 8h/24h、實機、乾淨 Windows、10 分鐘新手驗收 NOT RUN。
- 初次 `final-10000-verification.txt` PASS22/FAIL1 保留；不得以成功重試刪除失敗或把 ABI1 報告改標 ABI2。更早 `integration-10000.txt` 僅為歷史基線。
- `current-ui.txt` 先前 UI smoke 有 13 條 PASS、DPI=96、截圖目錄；實際 Designer/多螢幕/人工操作仍未執行。
- PowerShell 建置/測試腳本 PS5.1/PS7 AST、參數、非零退出已檢查；本輪 build/ui/benchmark/publish/installer 五腳本實際執行皆 exit 0。

商用 gate 未通過；無商用 Inno 授權確認、未執行 8h/24h（續作依指示略過）、乾淨 OS、actual Designer/user onboarding、實機及客戶驗收；百萬筆已量測但無預算、待決策。詳 [TEST_MATRIX](../qa/TEST_MATRIX.md)。
