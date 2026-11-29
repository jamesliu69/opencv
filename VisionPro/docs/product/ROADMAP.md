# 分階段 Roadmap

對應 `todo.md` §32；各階段以下列完成條件作 gate，尚無整個階段 PASS。離線可自動化 gate 已於 HEAD `b48fa91e` 同版本通過（詳 [BENCHMARK](../qa/BENCHMARK.md)）。

| 階段 | 當前進展 | 尚須交付／退出條件 | 狀態 |
|---|---|---|---|
| 0 基線 | Solution、原生 ABI2 橋接、Designer、檔案儲存、Log、建置測試入口、文件；可重現建置 PASS；本機 commit b48fa91e | 本地產品 Git 與公開上游完全隔離（私有 repository）、Designer 實際開啟 | PENDING（離線 PASS） |
| 1 離線 MVP | 工程/生產/History、七種工具、Recipe、精靈、ROI、CSV/TXT；ABI2 self-test/UI smoke PASS | 完整操作與獨立真值驗收、所有錯誤路徑、影像及結果追溯、新手 10 分鐘 | PENDING（離線 PASS） |
| 2 量產與設備 | 單工件 Runtime、工件邊界暫停、file/folder metadata/replay、TCP/Modbus localhost、重試/序號與 ACK；ABI2 10k×2 PASS | 8h soak、相機 Adapter、實際 PLC/MES；需設備與授權 | BLOCKED（實機）；離線 10k PASS |
| 3 進階視覺 | 模板、Caliper、次像素、QR、棋盤內參/去畸變預覽 | 旋轉/尺度匹配、Fixture、幾何擬合、正式 Recipe 校正綁定/世界座標、OCR、多 ROI、實際標準件驗收 | PENDING |
| 4 商業發行 | History、品質 CSV、Log 搜尋、帳號、授權、備份/還原、開發版安裝腳本；self-contained ZIP/SBOM/installer 編譯 PASS | Quality UI/SPC 設定、保留策略、完整還原、實際安裝/升級/卸載、簽章、Inno 商用授權、乾淨 Windows、百萬筆、24h | PENDING（封裝編譯 PASS） |
| 5 AI/進階 | 核心 AOI 不依賴 AI | ONNX 模型、合法資料及評估、多相機、平行/DAG、MES | PENDING |

優先順序：先鎖定整合基線與可重現結果，再完成 UI/資料可靠性、離線長跑、硬體 Adapter 與正式校正綁定。品質統計要先證實樣本條件及計算正確性，才接至使用者畫面。硬體工作以離線模擬/介面開發為先，實機操作須經授權。下一輪工作參考 [TASKS](../development/TASKS.md)、[HANDOFF](../development/HANDOFF.md)。
