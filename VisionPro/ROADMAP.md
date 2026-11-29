# 開發計畫與商用驗收

需求唯一主規格為外層 `todo.md` 全部 36 節。現行 ABI2 開發中 Alpha；[需求矩陣](docs/development/REQUIREMENTS_MATRIX.md) 記錄已實作、實際驗收及剩餘缺口，[測試證據](docs/qa/TEST_MATRIX.md) 分開版本，不以歷史成功代替新工作樹。

| 階段 | 現有進展 | 尚需驗收／功能 |
|---|---|---|
| 0 基線 | 原生 OpenCV、.NET10 WinForms、固定 Designer、檔案儲存、建置腳本 | 實際 VS Designer、人工作業及私有散布審查 |
| 1 離線 AOI | 快速精靈、ROI、線性/DAG、Recipe 版本、檢測、History | 客戶真值、完整人工操作、10 分鐘新手 |
| 2 生產 | 單工件 gate、離線取像、TCP/Modbus/Serial 模擬、HTTP MES outbox、暫停/復原 | 工業相機 SDK、實體 PLC/MES、實際節拍/錯配；多相機群組與通訊剩餘能力依矩陣 |
| 3 進階視覺 | 原生前處理、Blob、定位、校正、幾何量測、OCR/OCV、工業條碼 | 擴充工具的適用範圍、客戶光學/標準件/MSA；不得以像素量測冒稱物理精度 |
| 4 商業交付 | SPC/報表、歷史重檢、完整資料根備份、容量、管理員保留政策、稽核/授權 | 實際安裝、升級、卸載、資料隔離、商業授權、簽章、商標、百萬筆 |
| 5 AI | ONNX CPU 四類推論、模型版本、獨立真值評估 | 其他模型契約/GPU/AI OCR/標註擴充及客戶獨立資料；不得聲稱已訓練模型 |

以安全、資料正確性、完整可操作功能及短回歸為優先；硬體操作與正式商業發行須另行授權。詳 [產品 Roadmap](docs/product/ROADMAP.md)。
