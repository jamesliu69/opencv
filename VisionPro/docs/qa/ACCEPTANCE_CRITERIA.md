# 驗收門檻

依 todo.md §29、§32。只有實際可重現證據才可改為 PASS；各門檻獨立，不因其他門檻 PASS 自動通過。

| Gate | 可接受條件 | 現況 |
|---|---|---|
| G1 建置 | Release C#/C++、ABI、依賴、鎖定版本、0 未處理建置錯誤 | 歷史建置 PASS；最新 ABI2 Release/CTest/publish PENDING |
| G2 UI | 所有固定 Form Designer 開啟及固定控件可編輯、所有操作、1366×768/1920×1080 等、DPI/多螢幕/F11/Esc、保存截圖 | 歷史 UI smoke PASS；最新 ABI2 PENDING；完整 NOT_RUN |
| G3 離線檢測 | 已知真值 OK/NG、錯誤/取消/逾時不假 OK、正確 ROI/配準、唯一 RequestId、結果/影像/Recipe 追溯 | PENDING（最新整體證據） |
| G4 資料 | XML/CSV 邊界與損壞、鎖、磁碟、權限、中斷、Recovery、備份還原；無重複或無聲遺失 | ABI1 檔案回歸 PASS；ABI2 PENDING；Windows 強制重啟與百萬筆 NOT_RUN |
| G5 通訊 | TCP/Modbus localhost 真實封包、ACK/去重、重啟/逾時、結果一對一及不重複檢測 | PENDING（最新整體報告）；實機 BLOCKED |
| G6 安全 | 首次設定無預設密碼、角色拒絕、鎖定/閒置、稽核、授權篡改/日期/綁定/feature、未授權不能操作 | ABI1 回歸 PASS；ABI2 PENDING；正式簽發與產品 gate PENDING |
| G7 品質 | 日良率及 NG Pareto 可追溯、數值真值與分組、Cp/Cpk/Pp/Ppk 明確限制、缺條件回傳理由 | PENDING（ABI2 整合及完整 SPC UI） |
| G8 穩定 | ≥10000 離線循環、8h、正式發行前 ≥24h；零未處理例外、錯配、必要資料遺失；趨勢無無界成長，受控停止/復原 | ABI1 10k PASS；ABI2 10k NOT_RUN；8h/24h NOT_RUN |
| G9 實機 | 真實相機、光學、PLC/MES；客戶獨立樣本；FAR/FRR、Precision/Recall、MSA/Gauge R&R、客戶精度及節拍門檻 | BLOCKED（設備、客戶資料、授權） |
| G10 發行 | 乾淨 Windows、自含式依賴、安裝及移除、商標、SBOM/授權、簽章、備份維護、私有發行通道 | 隔離 installer fixture compile PASS；完整產品/乾淨 Windows NOT_RUN；Inno 商用授權 BLOCKED |

新增獨立 gate：真實新手 10 分鐘操作、百萬筆、實際 VS Designer、8h/24h 均 NOT_RUN。棋盤校正與 metadata 需 ABI2 整合驗收，不能替代實際 MSA/精度。

客戶驗收數值不得任意設定。工程樣本與驗收樣本獨立，依實際光學條件與節拍確認 FAR/FRR、Confusion Matrix、Measurement Error、Repeatability。未建立對應規格的 SPC 不應顯示能力值。任何 ERROR/TIMEOUT/NOT_INSPECTED 均不得作 OK。
