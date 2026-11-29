# 開發任務與驗證狀態

PASS 限實際報告所涵蓋的功能及版本。詳 [需求矩陣](REQUIREMENTS_MATRIX.md) 與 [TEST_MATRIX](../qa/TEST_MATRIX.md)。

| ID | 任務 | 現況 |
|---|---|---|
| T01 | 原生 ABI2、Release、完整 self-test/UI | 已有短回歸；最新報告見 TEST_MATRIX，新增程式需重跑 |
| T02 | ABI2 file/folder metadata、Frame 關聯、取消/重播 | 離線已驗證 |
| T03 | 棋盤/ChArUco/圓點、內參、平面校正及 Recipe | 離線真值已驗證；實際標準件未驗收 |
| T04 | TCP/Modbus localhost、Serial、pause boundary、MES | 已驗證本機/模擬；實體 BLOCKED |
| T05 | 固定 Designer、UI smoke | 已有 54 項以上的分批 smoke 證據；以相符最新報告為準 |
| T06 | 實際 VS Designer、多螢幕 DPI、人工操作、10 分鐘新手 | NOT_RUN |
| T07 | XML/TXT/CSV、交易、完整資料根備份、Recipe | 離線已驗證 |
| T08 | 帳號、角色、離線授權、稽核 | 開發版離線已驗證 |
| T09 | Quality Mode、SPC、報表、TXT Log | 離線及固定 UI 已驗證 |
| T10 | ABI1 10k 初次 | 歷史 FAIL（22/1） |
| T11 | ABI1 檔案儲存修正版 10k | 歷史 PASS（24/0、10000 persisted、0 mismatch） |
| T12 | ABI2 b48fa91e 10k×2 | 歷史 PASS（29/0、0 mismatch）；不代表現版 |
| T13 | 百萬筆及 Windows 實際異常重啟 | NOT_RUN |
| T14 | 真實相機/PLC/MES、標準件/客戶資料/MSA | BLOCKED |
| T15 | 備份、容量、Log 保留、OK/NG 圖與 CSV 封存 | 離線真值及完整性已驗證；正式客戶刪除策略須授權 |
| T16 | build/test/benchmark/UI/publish/installer 腳本 | 早期完整發行腳本有成功證據；現行擴充工作樹需相符開發包重驗 |
| T17 | Inno DEVELOPMENT installer | b48fa91e 真實 payload 編譯歷史 PASS；乾淨 OS、安裝/升級/卸載 NOT_RUN |
| T18 | 商用授權、簽章、SBOM、商標 | 歷史 SBOM；Inno commercial BLOCKED；現版需審查 |
| T19 | 私有散布與 OS/人員驗收 | PENDING/NOT_RUN |
| T20 | 進階 AOI、ONNX、OCR、DAG/子流程 | 多數已實作且短測驗證；剩餘能力見完整矩陣 |
| T21 | 進階多相機、設備協議、AI 標註 | 依各專項實際證據更新，不把程式碼存在當通過 |
