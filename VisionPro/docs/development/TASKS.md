# 開發任務與驗證狀態

PASS 限特定版本及證據；PENDING＝原始碼或驗收待完成，NOT_RUN＝未執行，BLOCKED＝外部條件未具備，FAIL＝實際失敗。

合併進度表：以含證據路徑的項目為主；合併自兩條平行開發線（進階工具／AI／通訊 與 校正綁定／SPC／資料維護），合併後須以同一工作樹重跑 build + self-test 再更新。詳 [需求矩陣](REQUIREMENTS_MATRIX.md) 與 [TEST_MATRIX](../qa/TEST_MATRIX.md)。

| ID | 任務 | 狀態 |
|---|---|---|
| T01 | ABI2 Release Solution、Native CTest、完整 self-test | PASS（HEAD b48fa91e：0 warning/0 error；CTest 3/3；整合 29 PASS/0 FAIL；`.build/evidence/build-20261129-140442-124-0a4d0484`）。本輪續作（71e5e15b6b 之後）：整合 self-test **37 PASS/0 FAIL**（`.build/evidence/test-20261129-191039-793-c75ff8ed`） |
| T02 | ABI2 file/folder metadata、Frame correlation、取消/重播 | PASS（同上；10k 兩輪 0 mismatch） |
| T03 | 棋盤校正、版本與有效期、去畸變 | PASS（離線）；本輪完成正式 Recipe 校正綁定（校正 Id+Version、發布/載入 fail-closed）、公制尺度與夾具原點、mm 與 px 並陳、金樣本與候選皆去畸變；公制合理邊界為工程預設待產品確認；實機 BLOCKED |
| T04 | Modbus localhost 序號/ACK/重啟、pause boundary | PASS（模擬） |
| T05 | 固定 Designer、UI smoke | PASS（HEAD b48fa91e 自動化 23 項；`.build/evidence/ui-20261129-140610-890-7b0bfdd6`）。本輪 verify-ui.ps1 183 PASS、11 個對話框於 1366×768 工作區完整顯示且截圖含控制項內容（`.build/evidence/ui-20261129-191724-721-e9babdf5`）；VS Designer 人工驗收未執行 |
| T06 | VS Designer、DPI/多螢幕、全部人工操作、10 分鐘新手 | NOT_RUN |
| T07 | XML/TXT/CSV、pending、去重、影像、備份還原、Recipe | PASS（Results/2；檔案鎖、交易及復原回歸） |
| T08 | 帳號、角色、離線授權、稽核 | PASS（離線開發版測試）；本輪新增 `Users.audit.log` 雜湊鏈、僅附加 DACL、v1→v2 遷移、稽核壓縮與 10 萬筆增長回歸 PASS；以標準使用者實測僅附加 NOT_RUN |
| T09 | 品質統計/CSV、TXT Log 搜尋 | PASS（統計及報表 UI smoke）；本輪完成正式 SPC 規格 XML、主從式輸入 UI 與多檔原子提交；單邊規格不計算能力值、管制圖僅數據/CSV（無圖形化即時管制） |
| T10 | ABI1 10k 初次 | FAIL（PASS22/FAIL1，保留原報告） |
| T11 | ABI1 儲存修正版 10k | PASS（PASS24/FAIL0，10000 persisted、0 mismatch） |
| T12 | ABI2 10k | PASS（HEAD b48fa91e）：framework-dependent `.build/evidence/benchmark-20261129-140652-671-a1dc3ddc`（29/0、10000 persisted、0 mismatch、448.9 s）；self-contained 發行包 `dist/publish-20261129-141609-101-4fc21909`（29/0、0 mismatch、374.3 s）。續作 framework-dependent `.build/evidence/benchmark-20261129-191330-438-74f1356a`（37/0、10000 persisted、0 mismatch、168.8 s、RSS 平穩）；合併後（HEAD d1815640f0）self-contained 發行包 `dist/publish-20261202-085732-693-308b3e4e`（83/0、10000 persisted、0 mismatch、108.9 s） |
| T13 | 8h/24h、百萬筆及 Windows 實際掉電重啟 | 百萬筆已量測（功能 PASS 18/0；count 735 s、query 771 s、export 790 s，無明文預算；`.build/evidence/scale-test-20261129-170419-219-6a94ca44`）；8h/24h 本輪依指示略過（NOT_RUN）；Windows 實際掉電重啟 NOT_RUN |
| T14 | 真實相機/PLC/MES、標準件、客戶真值/MSA | BLOCKED |
| T15 | 全資料根 ZIP 備份、新目錄還原、保留政策、自動備份 | PASS（離線）：全根 ZIP＋SHA-256 清單、驗證、新目錄還原、Log 與結果影像保留清理、每日自動備份排程（`.build/evidence/test-20261129-191039-793-c75ff8ed`）；整筆檢測紀錄到期刪除為待決產品決策；異機媒體/實機還原演練 NOT_RUN |
| T16 | build/test/benchmark/soak/UI/publish/installer 腳本 | PASS（HEAD b48fa91e）：build/ui/benchmark/publish/installer 五腳本實際執行皆 exit 0 並產出同版本證據；soak 腳本僅 AST 檢查（NOT_RUN）。本輪：`scripts/build.ps1` 為新建（此前從未存在，舊文件引用不實）、新增 `scripts/scale-test.ps1`；test.ps1/verify-ui.ps1 本輪實際執行 PASS |
| T17 | Inno Setup 開發安裝器 | PASS 編譯（首次完整產品 payload；`dist/installer/installer-development-20261129-142437-964-582385c8`；39.8 MB；NotSigned）；2026-12-02 合併後以 Inno Setup 7.1.0 重編 PASS（`dist/installer/installer-development-20261202-090149-772-d21987e9`；53.3 MB；須 `-IsccPath` 指定）；實際安裝/升級/卸載/乾淨 Windows NOT_RUN |
| T18 | Inno 商用授權、正式簽章、SBOM/商標審查 | SBOM 產出 PASS（CycloneDX 1.5）；商用授權 BLOCKED（Non-commercial use only）；簽章/商標審查 PENDING |
| T19 | 乾淨 Windows、24h、客戶操作及 Git 私有隔離 | NOT_RUN；ABI 2 工作已提交為本機 commit b48fa91e，私有隔離由主代理確認 |
| T20 | 進階幾何、OCR、AI、硬體 Adapter | PENDING／實機 BLOCKED；本輪完成原生圓/線邊緣取樣與擬合原語（GeometryPrimitiveVerification PASS，尚未整合為 Recipe 工具）；每工具多 ROI 已完成（MultiRoiVerification PASS；`.build/evidence/integrate-A`，self-test 38/0）；Geometry 工具、OCR、AI、硬體 Adapter PENDING |


原始報告與數據見 [BENCHMARK](../qa/BENCHMARK.md)。最新證據由主代理追加；禁止將歷史 PASS 轉填新 ABI。
