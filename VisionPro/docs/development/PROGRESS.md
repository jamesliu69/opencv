# 開發進度

2026-11-29，主 checkout 現行 ABI2 工作樹。根目錄 [PROGRESS](../../PROGRESS.md) 記錄最新批次及報告，[需求矩陣](REQUIREMENTS_MATRIX.md) 為逐節功能範圍，[TEST_MATRIX](../qa/TEST_MATRIX.md) 為驗收事實。

## 本輪實作

原生/Managed：ABI2 8/16-bit 影像及完整 Frame 關聯；原生像素探測與幾何遮罩；前處理、定位、Blob/輪廓、幾何/複合量測、條碼/OCR/OCV；相機內參與平面校正；ONNX CPU 分類、偵測、語意分割、異常及獨立評估。校正只在有效尺寸、影像平面、效期及校正域中使用。

Recipe/Runtime：版本與 SHA、資源自含 ZIP、草稿衝突、版本比較、取像規格、人工光源宣告、線性/DAG 有界平行、條件與閉合子流程展開、工件邊界暫停、故障與取消。設備通訊以實際 localhost 封包、持久化 Request/ACK/MES outbox 及故障測試為證據；實體設備未連線。

UI/資料：固定 Designer/resx，工程、生產、品質及歷史模式，真實像素/疊圖/座標、ROI 編輯、報表、歷史重檢、完整資料根備份和隔離還原、容量 gate、Log 保留、受保護影像/CSV ZIP 封存、帳號與稽核。

## 歷史和驗證界線

保留 ABI1 初次 10k FAIL、ABI1 儲存修正版 24/0，較早 ABI2 b48fa91e 的 29/0、10k×2 與 installer 編譯；詳細證據在 [BENCHMARK](../qa/BENCHMARK.md)。最新工作樹僅依相符 Native DLL 的 build/短回歸和 UI 報告判定，不覆蓋失敗報告。無固定 8h/24h 強制 gate，長期穩定性/百萬筆/乾淨 Windows/實機/商用 gate 仍需實際驗收。
