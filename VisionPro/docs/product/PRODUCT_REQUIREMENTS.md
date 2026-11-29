# VisionPro 產品需求與現況

VisionPro 是暫定開發代號，非 Cognex 產品；現為 Windows x64 DEVELOPMENT Alpha，不是商業正式版。完整需求以外層 `todo.md` §1–36 為準，[逐節需求矩陣](../development/REQUIREMENTS_MATRIX.md) 與 [測試矩陣](../qa/TEST_MATRIX.md) 說明已實作、實際測試、限制及未完成項。

核心產品邊界：.NET10 WinForms 固定 Designer/resx，原生 C++ OpenCV ABI2/P/Invoke，不能使用資料庫或 C# OpenCV wrapper。正式產品資料以 XML/TXT/CSV、影像與 ZIP 保存；開發/發行 manifest、SBOM 與 TCP wire 可用 JSON。以不可變已發布 Recipe 檢測並持久化，ERROR/TIMEOUT/NOT_INSPECTED 不得判 OK。模型、校正、影像、量測及結果具版本、時間和雜湊關聯。

商用產品須經獨立客戶樣本、真實光學/設備、MSA/Gauge R&R、真實人員操作、資料耐久及乾淨 Windows 安裝/升級/卸載驗收。各商業門檻獨立；短測及模擬不替代現場結果。實際硬體/安全系統禁止無授權操作。
