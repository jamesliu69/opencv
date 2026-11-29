# 開發任務與驗證狀態

PASS 限特定版本及證據；PENDING＝原始碼或驗收待完成，NOT_RUN＝未執行，BLOCKED＝外部條件未具備，FAIL＝實際失敗。

| ID | 任務 | 狀態 |
|---|---|---|
| T01 | ABI2 Release Solution、Native CTest、完整 self-test | PASS（HEAD b48fa91e：0 warning/0 error；CTest 3/3；整合 29 PASS/0 FAIL；`.build/evidence/build-20261129-140442-124-0a4d0484`） |
| T02 | ABI2 file/folder metadata、Frame correlation、取消/重播 | PASS（同上；10k 兩輪 0 mismatch） |
| T03 | 棋盤校正、版本與有效期、去畸變 | PASS（離線）；世界座標/正式 Recipe 綁定未完成 |
| T04 | Modbus localhost 序號/ACK/重啟、pause boundary | PASS（模擬） |
| T05 | 固定 Designer、UI smoke | PASS（HEAD b48fa91e 自動化 23 項；`.build/evidence/ui-20261129-140610-890-7b0bfdd6`）；VS Designer 人工驗收未執行 |
| T06 | VS Designer、DPI/多螢幕、全部人工操作、10 分鐘新手 | NOT_RUN |
| T07 | XML/TXT/CSV、pending、去重、影像、備份還原、Recipe | PASS（Results/2；檔案鎖、交易及復原回歸） |
| T08 | 帳號、角色、離線授權、稽核 | PASS（離線開發版測試） |
| T09 | 品質統計/CSV、TXT Log 搜尋 | PASS（統計及報表 UI smoke）；正式 SPC 規格設定仍 PENDING |
| T10 | ABI1 10k 初次 | FAIL（PASS22/FAIL1，保留原報告） |
| T11 | ABI1 儲存修正版 10k | PASS（PASS24/FAIL0，10000 persisted、0 mismatch） |
| T12 | ABI2 10k | PASS（HEAD b48fa91e）：framework-dependent `.build/evidence/benchmark-20261129-140652-671-a1dc3ddc`（29/0、10000 persisted、0 mismatch、448.9 s）；self-contained 發行包 `dist/publish-20261129-141609-101-4fc21909`（29/0、0 mismatch、374.3 s） |
| T13 | 8h/24h、百萬筆及 Windows 實際掉電重啟 | NOT_RUN |
| T14 | 真實相機/PLC/MES、標準件、客戶真值/MSA | BLOCKED |
| T15 | 手動 ZIP 備份、新目錄還原、保留政策 | 有 UI/API；ABI2 離線回歸 PASS；自動保留/全資料根還原未完成 |
| T16 | build/test/benchmark/soak/UI/publish/installer 腳本 | PASS：build/ui/benchmark/publish/installer 五腳本本輪實際執行皆 exit 0 並產出同版本證據；soak 腳本僅 AST 檢查（NOT_RUN） |
| T17 | Inno Setup 開發安裝器 | PASS 編譯（首次完整產品 payload；`dist/installer/installer-development-20261129-142437-964-582385c8`；39.8 MB；NotSigned）；實際安裝/升級/卸載/乾淨 Windows NOT_RUN |
| T18 | Inno 商用授權、正式簽章、SBOM/商標審查 | SBOM 產出 PASS（CycloneDX 1.5）；商用授權 BLOCKED（Non-commercial use only）；簽章/商標審查 PENDING |
| T19 | 乾淨 Windows、24h、客戶操作及 Git 私有隔離 | NOT_RUN；ABI 2 工作已提交為本機 commit b48fa91e，私有隔離由主代理確認 |
| T20 | 進階幾何、OCR、AI、硬體 Adapter | PENDING／實機 BLOCKED |

原始報告與數據見 [BENCHMARK](../qa/BENCHMARK.md)。最新證據由主代理追加；禁止將歷史 PASS 轉填新 ABI。
