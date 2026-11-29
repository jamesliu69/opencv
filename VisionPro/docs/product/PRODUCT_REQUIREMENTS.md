# VisionPro 產品需求與現況

基準：2026-11-29；需求來源為外層 `todo.md` §1–32。VisionPro 是暫定開發代號，非 Cognex 產品。當前為 Windows x64 離線 Alpha，尚未達商業交付條件。

狀態定義：PASS＝有明確範圍的實際測試通過；PENDING＝功能或驗收仍需完成；BLOCKED＝缺少必要設備、資料或決策；NOT_RUN＝未執行該驗收。程式碼存在並不等於 PASS。

| 需求（todo.md） | 當前可用範圍／程式證據 | 狀態 |
|---|---|---|
| §3 原生 OpenCV | Native/、Imaging/，C ABI、P/Invoke、8/16-bit，原生三組 CTest | 歷史 PASS；ABI2 整體 PENDING |
| §6–7 Designer、全螢幕 | 固定 Form 的 Designer/resx、MainForm F11/Esc、DPI | 歷史 smoke PASS；ABI2 整體 PENDING；完整設計器及人工驗收 NOT_RUN |
| §8–13 無程式碼流程 | 工程頁、ROI、線性工具、快速精靈、亮/暗區、差異、品質、QR、模板、Caliper | PENDING（整體及實物正確性） |
| §14 校正、§15 AI | 已有棋盤校正/版本/有效期/去畸變預覽；世界座標、正式 Recipe 綁定、ONNX 未完成 | PENDING |
| §16 相機 | 離線 file/folder replay、ABI2 Frame metadata，實際相機 Adapter 未完成 | BLOCKED（設備/SDK） |
| §17–18 量產、交握 | Runtime 單工件與 pause boundary；TCP/Modbus localhost、RequestId/序號、ACK、逾時及 journal | PENDING（整體回歸）；實際 PLC/MES BLOCKED |
| §19–23 儲存、Recipe、Log | XML/TXT/CSV、影像、ZIP、SHA-256、日分區及交易；Serilog 分流 | ABI1 檔案儲存回歸 PASS；ABI2 整體及故障實測 PENDING |
| §24 History | 依日期、序號、批號、狀態篩選、原圖/疊圖、CSV、ZIP | PENDING（完整使用情境與百萬筆） |
| §25 品質 | Reporting/QualityStatistics：日良率、NG Pareto、量測、條件式 SPC 能力指標服務及 History CSV 匯出 | PENDING（ABI2 整體驗證與完整 SPC 設定 UI）；不可宣稱有完整 Quality Mode |
| §26 資料保留 | ZIP 驗證備份、獨立目錄還原 API/UI、低磁碟空間防護 | PENDING（保留政策、排程、完整資料根備份還原） |
| §27 權限授權 | XML 本機帳號、稽核、鎖定、簽章 XML 授權、功能 gate | ABI1 回歸 PASS；ABI2 與商用簽發流程 PENDING |
| §28–31 商用穩定、發行 | 建置腳本、自含式發行、SBOM、soak、Inno unsigned DEVELOPMENT 安裝器腳本 | NOT_RUN（8h/24h、乾淨 Windows）；商業發行 PENDING；Inno Non-commercial use only 授權 BLOCKED |

核心產品邊界：操作員只使用已發布 Recipe，檢測結果僅在完成必要持久化後視為正常；ERROR/TIMEOUT/NOT_INSPECTED 不得判作 OK。硬體安全由獨立安全系統負責。產品須能離線運作，禁止資料庫及第三方 C# OpenCV wrapper。TCP wire 使用 JSON；正式資料與參數採 XML/TXT/CSV，不含 JSON 產品參數。建置鎖、SBOM 等開發/發行中繼資料可為 JSON。

商用放行：客戶已知真值獨立樣本、適用的 MSA/Gauge R&R、硬體、品質、資料、長時間與乾淨 Windows 驗收全部符合 [驗收準則](../qa/ACCEPTANCE_CRITERIA.md) 才能進入 Release Candidate，不能以 Alpha 或模擬結果作替代。
