# 測試矩陣與證據

最終整合回歸：`.build/evidence/merge-verified-selftest-20261130-025848.txt` 80 PASS/0 FAIL，100 persisted/0 mismatch（與 UI smoke 並行，mean 70.787 ms、P95 251.369 ms）。最後 production UI 修正後，僅測試 fixture 參考區尺寸修正，`.build/tool-editor-roi-layout-final-20261130/build.log` 0 warning/0 error，`ui-smoke.txt` exit 0、163 PASS/0 FAIL、DPI 96。原生 CTest 13/13。舊 build 的 EXE 鎖定失敗、舊 ROI UI 失敗和 78/1 報告保留。未執行實機、實際 VS Designer、全人工操作、乾淨 Windows 安裝及正式發行。

2026-11-30：現行整合起點 `f6ffbf8130` / `aee119ed00`。第一次合併後 Release 0/0、原生 CTest 13/13、`.build/evidence/merge-resume-selftest-20261130-024702.txt` 78/1；舊直刪影像契約測試失敗，benchmark 未執行。OPC UA localhost、多相機群組完整備份、校正綁定、歷史批次分頁、影像/CSV 封存及 Log 保留各項 PASS；最終整合版本仍須重新驗證。以下既有報告屬歷史版本，不是當前整體 PASS。

2026-11-29：現行 source ABI2，HEAD `b48fa91e8c37902b796af163349e1a65600a5ef2`。以下 ABI1、歷史 UI、隔離腳本測試分開記錄；未取得最新整體報告不得標 PASS。

最新 ABI2 同版本證據（全部於同一工作樹、同一 Native DLL 產出，詳 [BENCHMARK](BENCHMARK.md)）：

- **B** = `.build/evidence/build-20261129-140442-124-0a4d0484/`（build.ps1：build.log、ctest.log/xml、verification.txt）
- **U** = `.build/evidence/ui-20261129-140610-890-7b0bfdd6/`（verify-ui.ps1：ui-report.txt、截圖）
- **K** = `.build/evidence/benchmark-20261129-140652-671-a1dc3ddc/`（benchmark.ps1 -Cycles 10000）
- **P** = `dist/publish-20261129-141609-101-4fc21909/`（publish.ps1：self-contained、verification.txt、bom.json、build-manifest.json、ZIP+.sha256）
- **I** = `dist/installer/installer-development-20261129-142437-964-582385c8/`（installer.ps1：Setup.exe+.sha256、installer-build.log）

2026-12-02 合併後發行證據（HEAD `d1815640f0`，同一工作樹）：

- **P1** = `dist/publish-20261202-085732-693-308b3e4e/`（publish.ps1 -Cycles 10000：CTest 13/13、build 0 warning/0 error、self-contained、verification.txt、bom.json、build-manifest.json、ZIP+.sha256）
- **I1** = `dist/installer/installer-development-20261202-090149-772-d21987e9/`（installer.ps1 以 Inno Setup 7.1.0 編譯：Setup.exe+.sha256、installer-build.log、installer-status.txt）

2026-11-29 續作證據（`71e5e15b6b` 之後的本機變更；同一最終程式樹）：

- **T** = `.build/evidence/test-20261129-191039-793-c75ff8ed/`（test.ps1 -Cycles 100：test-report.txt，TOTAL 37/0）
- **U2** = `.build/evidence/ui-20261129-191724-721-e9babdf5/`（verify-ui.ps1：ui-report.txt 183 PASS、截圖 `ui-c3a605997af246198bc3d32473b4a633`）
- **A1** = `.build/evidence/integrate-A/`（多 ROI 與對話框放大上限首次整合：build.log 0 warning/0 error、self-test.txt 38/0、ui-test.txt 206 PASS、截圖 `ui-f3d8c6c5b8684d989bcba78e828ec326` 含 `ToolEditor-multi-roi-selected-2.png`）；UI 追修（ROI 操作列可視、切換類型收斂）後的最終重跑見 T2、U3
- **T2** = `.build/evidence/test-20261129-205844-358-bb0352ec/`（多 ROI 與 UI 追修後 test.ps1 -Cycles 100：test-report.txt，TOTAL 38/0）
- **U3** = `.build/evidence/ui-20261129-205917-170-bcef8ac8/`（多 ROI 與 UI 追修後 verify-ui.ps1：ui-report.txt 218 PASS、截圖 `ui-154d16a20f3c469093a8ce1a8e9c7fbc`，含 `1366x768-_enginePage-multi-roi.png` 與單一 ROI 的 `ToolEditor.png`）
- **N** = `.build/evidence/integrate-G/native-build.log`（原生增量建置、CTest 3/3、新增 2 個僅附加匯出）
- **S** = `.build/evidence/scale-test-20261129-170419-219-6a94ca44/scale-report.txt`（scale-test.ps1 百萬筆；於 K1M 隔離副本執行後複製回主樹）
- **B2** = `dist/build-20261129-191254-438-539e043d/`（build.ps1 -Cycles 100：build.log、ctest.log/xml、verification.txt）
- **K2** = `.build/evidence/benchmark-20261129-191330-438-74f1356a/`（benchmark.ps1 -Cycles 10000）

2026-12-02 審查修復證據（HEAD `d2e39ceacf` 之後；唯讀審查找出的缺陷逐一修復並重跑）：

- **T-S** = `.build/evidence/test-20261202-081705-221-93045c30/`（安全稽核與帳號鎖定修復後 test.ps1 -Cycles 100：test-report.txt，TOTAL 81/0；修復前的失敗證據 `.build/evidence/S/security-first-fail.txt` 78/2）
- **U-S** = `.build/evidence/ui-20261202-081752-376-ce24973d/`（verify-ui.ps1：ui-report.txt 265 PASS、截圖 `ui-043ad6bc5593482b8a44c7c2c7c98d28`）
- **T-SE** = `.build/evidence/test-20261202-082529-021-45a7e6f1/`（再加入紀錄 ErrorCode：test.ps1 -Cycles 100，TOTAL 82/0；修復前的失敗證據 `.build/evidence/E/error-code-first-fail.txt`）
- **U-SE** = `.build/evidence/ui-20261202-082615-292-f88f3b9b/`（verify-ui.ps1：265 PASS、截圖 `ui-2450ea4b2bda4a4daf733b3f75aaef5e`）
- **T-D** = `.build/evidence/test-20261202-085255-949-e6e0b5dc/`（再加入儲存安全修復：test.ps1 -Cycles 100，TOTAL 83/0；修復前的失敗證據 `.build/evidence/D/test-first-fail-20261201T235927Z.txt` 80/1，唯一失敗為 Results junction 仍被備份）
- **U-D** = `.build/evidence/ui-20261202-085342-708-aca7ea31/`（verify-ui.ps1：265 PASS、截圖 `ui-3226ecadc9c34420ac1681044005f517`）

| 驗收項目 | 入口／證據 | 狀態 |
|---|---|---|
| ABI2 Release Solution、Native ABI/CTest、離線全套 | scripts/build.ps1、test.ps1、Verification.cs | **PASS**（B）：0 warning/0 error、CTest 3/3、TOTAL 29/0；續作 **PASS**（B2、T）：0 warning/0 error、CTest 3/3、TOTAL 37/0 |
| ABI2 file/folder metadata、取消、replay | ImageSourceVerification、Runtime/Storage 回歸 | **PASS**（B、K） |
| 棋盤角點/校正版本/有效期/去畸變 | CalibrationVerification | **PASS**（B、K）；Recipe 綁定見下列 |
| Recipe 校正綁定、公制尺度/夾具座標、金樣本與候選皆去畸變 | CalibrationBindingVerification | **PASS**（T）；公制合理邊界為工程預設待產品確認；實機 BLOCKED |
| SPC 規格 XML、主從式輸入 UI、多檔原子提交 | CapabilitySpecificationVerification、UI VerifyInputs | **PASS**（T、U2）；單邊規格不計算能力值 |
| 完整資料根 ZIP、無損封存、安全自動備份、歷史裁切狀態 | DataRootBackupVerification、StorageMaintenanceVerification、HistoricalPrunedVerification、ArtifactRetentionVerification、LogRetentionVerification | 整合專項 5/5 PASS（.build/historical-pruned-runner/first-result.txt）；junction、鎖檔、時鐘倒退及舊 ZIP 保留；異機/實機演練 NOT_RUN |
| 儲存容量不足不取像、不回報 OK、等級變化警示 | StorageSpaceVerification | **PASS**（T）；預警 5 GiB／不足 1 GiB 為開發預設 |
| 稽核雜湊鏈、僅附加 DACL、v1→v2 遷移、10 萬筆增長 | SecurityScaleVerification | **PASS**（T）；以標準使用者實測僅附加 NOT_RUN |
| 歷史分頁、匯出取消與範圍篩選 | HistoryPagingVerification | **PASS**（T） |
| 幾何量測原語（放射/線帶次像素邊緣取樣、圓/線擬合、離群值拒絕） | GeometryPrimitiveVerification、Native CTest | **PASS**（N、T）；合成抗鋸齒影像，不等同實機量測精度 |
| 每工具多 ROI（AND 語意、schemaVersion 2 `<Regions>`、單一 ROI XML 位元組不變、全影像座標疊圖、ROI 操作列於 1366×768 不必捲動、切換為 Caliper／模板定位時詢問是否只保留選取 ROI） | MultiRoiVerification、verify-ui.ps1（ToolEditor 多 ROI 截圖） | **PASS**（A1、T2、U3）；Caliper 與模板定位不支援多 ROI（驗證拒絕） |
| 自我測試看門狗與每檢查同步內容重置 | Verification.cs | 機制已加入（T 執行未觸發）；逾時 20 分鐘＋5 ms×cycles 即記 FAIL 並 exit 2 |
| 管理員切換套用帳號鎖定、相機／Serial／AI 匯入稽核、撤權時取消 AI 匯入並於發布前重新驗證、閒置到期登出稽核 | SecurityVerification、AiVerification、SerialVerification | **PASS**（T-S、U-S）；`Users.xml` 專屬 DACL 與首次密碼政策屬產品決策（K17、K18） |
| 正式紀錄 ErrorCode（封閉代碼集、舊 XML/CSV 位元組不變）、DAG 循環拒絕、配方套件部分匯入失敗後重試 | RecordErrorCodeVerification、FlowVerification、RecipePackageVerification | **PASS**（T-SE、U-SE） |
| 儲存安全：Results junction 不得進入備份、未知版面項目拒絕、`DaySeal.txt` 遺失或不一致時停止寫入、還原解壓上限與可用空間、破壞性操作 Application Log 摘要、整筆清除逐筆稽核與日期變更拒絕、備份／還原管理員授權、含 `~` 路徑拒絕 | StorageSafetyVerification、DataRootBackupVerification、ArtifactRetentionVerification、LogRetentionVerification、StorageVerification | **PASS**（T-D、U-D）；以標準使用者實測檔案權限 NOT_RUN |
| Modbus 本機 TCP 封包/序號/ACK/重啟、pause boundary | ModbusVerification、Verification | **PASS**（B、K）；實機 BLOCKED |
| 原生工具、Recipe XML、Runtime、持久化及追溯、TCP journal | B、K verification.txt | **PASS**（ABI2）；含間歇失敗修正，見 BENCHMARK |
| Storage 故障注入、CSV、ZIP 還原、品質、Log、安全、離線授權 | 同上；StorageVerification 等 | **PASS**（ABI2） |
| 初次 10k | final-10000-verification.txt | ABI1 FAIL（PASS22/FAIL1），保留 |
| 修正後 10k | final-10000-retry-verification.txt | ABI1 PASS24/FAIL0；10000 persisted、0 mismatch |
| ABI2 10k（framework-dependent） | scripts/benchmark.ps1 -Cycles 10000 | **PASS**（K）：29/0、10000 persisted、0 mismatch、448.9 s |
| ABI2 10k（self-contained 發行包） | publish.ps1 內建 | **PASS**（P）：29/0、10000 persisted、0 mismatch、374.3 s；合併後重跑 **PASS**（P1）：83/0、10000 persisted、0 mismatch、108.9 s |
| 續作 10k（framework-dependent） | scripts/benchmark.ps1 -Cycles 10000 | **PASS**（K2）：37/0、10000 persisted、0 mismatch、168.8 s |
| ABI2 UI smoke | verify-ui.ps1 | **PASS**（U）：23 條、DPI=96、1366×768/1920×1080、10 dialog |
| 對話框納入 1366×768 工作區、截圖含控制項內容、放大上限＝所在螢幕工作區 | verify-ui.ps1（DialogSizing） | **PASS**（U2、U3）：11 個對話框、DPI=96；多螢幕 DPI/螢幕閱讀器 NOT_RUN |
| 實際 Visual Studio Designer、所有按鈕、實際多螢幕 DPI | 人工操作 | NOT_RUN |
| 新手 10 分鐘獨立操作 | 真實使用者 | NOT_RUN |
| 8h / 24h soak | scripts/soak-test.ps1 -Seconds 28800 / 86400 | NOT_RUN（2026-11-29 續作依指示略過） |
| 百萬筆 Query/Count/Export | scripts/scale-test.ps1 -Rows 1000000 | **PASS 功能**（S）：18/0；count 735 s、query 771 s、export 790 s、峰值工作集 101 MB；無明文預算，不宣稱符合 |
| Windows 實際掉電/強制重啟後 Recovery | 隔離 OS | NOT_RUN |
| 實際相機/PLC/MES/光學/標準件/客戶真值 | 實體設備及授權 | BLOCKED |
| PowerShell AST、命令與 failure exit | PS5.1/PS7、非零退出 | PASS（腳本檢查）；HEAD b48fa91e 的 build/ui/benchmark/publish/installer 五腳本實際執行皆 exit 0；續作的 test.ps1/verify-ui.ps1 實際執行 PASS |
| Inno Setup 6.7.1 隔離 fixture | ISCC compile、NotSigned | PASS（僅文字 fixture，非產品） |
| 完整產品 installer 編譯（首次以真實 payload） | installer.ps1 | **PASS 編譯**（I）：39.8 MB、NotSigned；安裝/升級/卸載 NOT_RUN；合併後以 Inno Setup 7.1.0 重編 **PASS 編譯**（I1）：53.3 MB、NotSigned、編譯器標示 Non-commercial use only |
| 開發版 self-contained ZIP/SHA/SBOM | publish.ps1 | **PASS**（P，HEAD b48fa91e）：304 檔案、CycloneDX 1.5、8 components；合併後重跑 **PASS**（P1）：76,050,313 bytes ZIP＋SHA-256、bom.json、CTest 13/13 |
| 乾淨 Windows 安裝、啟動、升級、卸載、資料保留 | 隔離 OS | NOT_RUN |
| 商用 Inno 授權及簽章 | 編譯器 Non-commercial use only | BLOCKED |

證據均保留在 `.build/evidence/` 或各次獨立發行 stage。主代理需追加實際命令、退出碼、版本、完整輸出及截圖；不得覆寫舊報告。數據見 [BENCHMARK](BENCHMARK.md)。
