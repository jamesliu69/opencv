# 開發計畫與商用驗收

現行開發基線為 ABI 2；階段尚未整體 PASS。參見 [分階段計畫](docs/product/ROADMAP.md) 與 [TASKS](docs/development/TASKS.md)。

| 階段 | 已具備原始碼 | 退出條件／剩餘工作 |
|---|---|---|
| 0 基線 | 原生 ABI 2、Solution、Designer、XML/TXT/CSV、建置腳本 | 最新完整可重現建置、私有 Git 隔離、VS Designer |
| 1 離線 MVP | 七工具、ROI、Recipe、快速精靈、History | 最新 ABI2 回歸、獨立真值、實際操作及新手驗收 |
| 2 生產 | 單工件、offline file/folder metadata、pause boundary、TCP/Modbus localhost、journal | ABI2 10k、8h、實際相機 Adapter/PLC/MES、節拍/錯配驗收 |
| 3 進階視覺 | 模板、Caliper、QR、棋盤校正/去畸變預覽 | 校正與 Recipe/量測綁定、標準件/世界座標、完整進階幾何/OCR |
| 4 商業交付 | 權限、授權、備份還原、品質 CSV、Log、開發版包裝腳本 | 完整 SPC UI、資料保留/百萬筆/24h、乾淨 Windows、Inno 商業授權、簽章/SBOM/商標、客戶驗收 |
| 5 AI | 核心 AOI 不依賴 AI | 合法模型及資料、ONNX、多相機、並行流程及 MES |

ABI1 檔案儲存修正版曾通過 10k；不替代 ABI2 驗收。8h、24h、百萬筆、乾淨 Windows、實際 Designer/新手操作均 NOT_RUN；硬體與客戶驗收 BLOCKED。任何階段未完成必要 gate 不得稱商業正式版。
