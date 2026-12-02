# 驗收門檻

依 todo.md §29、§32 及使用者最新短回歸優先決策。各 gate 獨立，實際結果見 [TEST_MATRIX](TEST_MATRIX.md)，不得由較早版本推定。

| Gate | 可接受條件 | 現況（2026-11-29，HEAD b48fa91e 與其後之本輪續作） |
|---|---|---|
| G1 建置 | Release C#/C++、ABI、依賴、鎖定版本、0 未處理建置錯誤 | **PASS**：build.ps1 0 warning/0 error、CTest 3/3、pin 全核對；self-contained publish PASS。本輪基線 `dist/build-20261129-160600-261-dca71fee`（CTest 3/3、29/0） |
| G2 UI | 所有固定 Form Designer 開啟及固定控件可編輯。啟動依實際螢幕無框全螢幕，雙影像、工具、結果及操作列隨可用空間伸展。工程設定在父窗螢幕工作區展開。現場螢幕、多解析度、跨螢幕 DPI、F11/Esc 與操作流程驗收，保存螢幕邊界、DPI 及截圖 | 新版驗收待同版本報告。自動化逐一檢查本機可用螢幕，另測實際工作區 100%／90%／80% 尺寸。2026-11-29 歷史 UI 183 PASS（`.build/evidence/ui-20261129-191724-721-e9babdf5`）保留；現場螢幕、實際 VS Designer、跨螢幕 DPI 及全部人工操作 NOT_RUN |
| G3 離線檢測 | 已知真值 OK/NG、錯誤/取消/逾時不假 OK、正確 ROI/配準、唯一 RequestId、結果/影像/Recipe 追溯 | **PASS（離線）**：本輪 self-test 37/0（`.build/evidence/test-20261129-191039-793-c75ff8ed`）；實機 BLOCKED |
| G4 資料 | XML/CSV 邊界與損壞、鎖、磁碟、權限、中斷、Recovery、備份還原；無重複或無聲遺失 | **PASS（離線）**：本輪全資料根備份/新目錄還原、保留清理、稽核雜湊鏈與僅附加權限、儲存容量不足不回 OK 回歸 PASS；百萬筆已量測（功能 PASS、無預算）；Windows 強制重啟 NOT_RUN |
| G5 通訊 | TCP/Modbus localhost 真實封包、ACK/去重、重啟/逾時、結果一對一及不重複檢測 | **PASS（localhost 模擬）**：含間歇失敗修正；實機 BLOCKED |
| G6 安全 | 首次啟動可用預設管理員 `admin` 與空密碼登入且不強制修改；角色拒絕、鎖定/閒置、稽核、授權篡改/日期/綁定/feature、未授權不能操作 | **離線帳號流程 PASS**。預設空密碼、重設密碼及重複初始化驗證通過（`dist/build-20261130-070749-164-626a5931/verification.txt`）。實際首次登入視窗操作 NOT_RUN。2026-11-29 歷史基線驗證的是無預設密碼的初始化流程，稽核雜湊鏈、僅附加 DACL 與 v1→v2 遷移回歸 PASS。正式簽發、可信時間、撤銷及產品 gate PENDING |
| G7 品質 | 日良率及 NG Pareto 可追溯、數值真值與分組、Cp/Cpk/Pp/Ppk 明確限制、缺條件回傳理由 | **PASS（離線）**：SPC 規格 XML、主從式輸入 UI 與能力計算回歸 PASS；單邊規格不計算能力值；圖形化即時管制 PENDING |
| G8 穩定 | ≥10000 離線循環、8h、正式發行前 ≥24h；零未處理例外、錯配、必要資料遺失；趨勢無無界成長，受控停止/復原 | **部分 PASS**：ABI2 10k × 2 輪（10000 persisted、0 mismatch、RSS 平穩）；續作 10k 再跑一輪（37/0、10000 persisted、0 mismatch、168.8 s、每 1000 筆 RSS 117.6–123.7 MB）；8h/24h NOT_RUN（續作依指示略過） |
| G9 實機 | 真實相機、光學、PLC/MES；客戶獨立樣本；FAR/FRR、Precision/Recall、MSA/Gauge R&R、客戶精度及節拍門檻 | BLOCKED（設備、客戶資料、授權） |
| G10 發行 | 乾淨 Windows、自含式依賴、安裝及移除、商標、SBOM/授權、簽章、備份維護、私有發行通道 | **部分 PASS**：self-contained ZIP + SBOM（CycloneDX 1.5）+ 完整產品 installer 編譯 PASS（unsigned）；合併後（HEAD d1815640f0）publish 與 installer 編譯重跑 PASS（P1/I1，Inno Setup 7.1.0）；乾淨 Windows 安裝 NOT_RUN；Inno 商用授權 BLOCKED |

新增獨立 gate：真實新手 10 分鐘操作、實際 VS Designer、8h/24h（本輪依指示略過）均 NOT_RUN；百萬筆已量測（功能 PASS 18/0、無明文預算，詳 [BENCHMARK](BENCHMARK.md)）。棋盤校正與 Recipe 綁定已整合離線驗收，不能替代實際 MSA/精度。

客戶驗收數值不得任意設定。工程樣本與驗收樣本獨立，依實際光學條件與節拍確認 FAR/FRR、Confusion Matrix、Measurement Error、Repeatability。未建立對應規格的 SPC 不應顯示能力值。任何 ERROR/TIMEOUT/NOT_INSPECTED 均不得作 OK。
