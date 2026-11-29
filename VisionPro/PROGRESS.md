# VisionPro 開發進度（2026-11-29）

主 checkout：`D:\Repo\opencv\VisionPro`，目前為 ABI2 開發中 Alpha，HEAD `71e5e15b6b` 加未提交功能擴充；工作樹真實狀態以 Git 為準。沒有擅自提交、推送、合併或發行。

現有功能、驗收證據及邊界以 [完整需求矩陣](docs/development/REQUIREMENTS_MATRIX.md)、[TASKS](docs/development/TASKS.md)、[TEST_MATRIX](docs/qa/TEST_MATRIX.md)、[BENCHMARK](docs/qa/BENCHMARK.md) 為準。原生 OpenCV、固定 Designer、XML/TXT/CSV、DAG、幾何 ROI、校正、傳統 AOI、ONNX CPU、工業文字、歷史重檢、品質管理、完整資料根備份和本機通訊皆已有實作；不同模組的已驗證範圍及限制見矩陣。

## 最新已收取的報告

- Native：`.build/composite-native/ctest.log`，12/12。
- Managed：`.build/evidence/feature-expansion-regression-12.txt`，66 PASS/0 FAIL、100 筆 persisted、0 mismatch；Build-15 有一個 nullable warning，後續已修正，需新報告確認。
- UI：`.build/evidence/feature-expansion-ui-08.txt`，54 PASS、96 DPI；此為複合量測整合時的版本，不代表後續新增 UI 已驗收。
- 相位／ECC 原生專項 CTest 與 P/Invoke 已 PASS；後續完整整合與其他新工具證據以最新測試矩陣為準。

先前 ABI1 10k 初次 FAIL 及修正版 24/0、較早 ABI2 b48fa91e 10k×2 及 DEVELOPMENT installer 編譯保留於 BENCHMARK。不得當成當前擴充工作樹的發行驗證。

## 商用 gate

仍未放行。實體設備、光學／標準件／客戶真值、百萬筆、實際 VS Designer、使用者獨立操作、乾淨 Windows、商用授權、簽章及商標須另行驗收。依最新指令，不以固定長測延誤功能開發，也不把未執行的長期穩定性標為通過。
