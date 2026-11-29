# 原始需求逐節對照

範圍：上層 todo.md 36 節。以下「已實作」不是整節商用 PASS；自動化驗收以 [TEST_MATRIX](../qa/TEST_MATRIX.md) 的對應實際證據為準。各項未驗收／限制不得解讀為已完成。Phase 商用完成需同時滿足功能、設備、客戶與發行門檻。

| 節 | 實作與現況 | 限制、未完成及必要驗收 |
|---|---|---|
| 1 開發目標 | 全螢幕無程式碼離線 AOI、配方、權限、歷史、品質、維護、AI 選用 | 未達正式商用發行；客戶與實機驗收 |
| 2 專案隔離 | 獨立 Solution/目錄；重用本機 OpenCV，未修改官方來源；禁止 push/merge | **BLOCKED：Git 隔離仍未成立**；git rev-parse --show-toplevel 為 D:/Repo/opencv，124 個現有追蹤產品檔案。本輪不改外層追蹤/index/歷史；先由使用者決定私有搬移方式，不可公開推送 |
| 3 技術 | .NET10 x64 WinForms + MSVC/CMake/Ninja、原生 ABI2 P/Invoke/SafeHandle、XML/TXT/CSV、Serilog；版本固定 | 全實機 Pixel Format、高解析度量產與 native buffer pool 需驗證 |
| 4 自主開發 | 實作、短測、修正、證據、續作；保留失敗報告 | 不執行固定長測、不自行提交或發行 |
| 5 架構 | Native、Imaging、Core、Runtime、Tools、Recipe、Storage、Communication、Security、UI、Tests 分責 | 現場擴充與大型工作負載仍需驗證 |
| 6 Designer | 固定 Designer.cs / resx，動態資料列非動態參數表單 | 實際 VS Designer 開啟、人工修改與多 DPI NOT_RUN |
| 7 UI／UX | 最大化、F11/Esc、工具／圖像／屬性／狀態；實際 1366×768、1920×1080 smoke | 全按鈕人工操作、真實多螢幕及設計審查 NOT_RUN |
| 8 操作模式 | Engineering、Production、Quality、History；角色和授權 | 客戶操作驗收 |
| 9 設定便利 | 草稿、版本比較、複製工具、Undo/Redo、預覽、合法欄位檢查 | 真實使用者驗收 |
| 10 新手精靈 | 規則式良／不良樣本輔助設定、獨立驗證、草稿 | 非 AI 訓練；新手 10 分鐘 NOT_RUN |
| 11 影像控件 | 原始 DN、像素/世界座標、放大、fit/1:1、十字線、overlay、8 ROI 形狀、群組移動、鎖定、Undo/Redo | 原始影像與幾何變換平面不可混淆；物理量測另驗 |
| 12 流程編輯 | 線性/DAG、有界平行、條件分支、資料依賴、封閉子流程模板、單工具/逐步預覽 | 離線多相機群組已通過原子提交／完整備份回歸；多相機同步實機未驗 |
| 13 工具庫 | 見下方分項；原生真值測試、Recipe/Runtime/疊圖/量測 | 每類實際瑕疵須經適用光學及客戶樣本驗收 |
| 14 校正 | Checkerboard、ChArUco、圓點、內參及平面校正、版本/有效期/重投影、世界座標、校正域、標準件數值驗證 | 只在合法平面和校正域有效；MSA/Gauge R&R/真實標準件 BLOCKED |
| 15 AI | ONNX Runtime CPU 分類、偵測、語意分割、異常；版本、NMS、疊圖、獨立真值評估與框標註/遮罩匯入 | 實例分割待最新實作與證據；OpenCV DNN、AI OCR、適用 GPU、客戶授權模型/精度未驗；無模型訓練宣稱 |
| 16 相機 | file/folder/replay 模擬、統一設定/Frame metadata、Windows preview | **BLOCKED**：實際工業相機、SDK、觸發/重連/控制能力須有合法可用設備與授權；不可假裝接入品牌 |
| 17 Runtime | 單工件 gate、Ready/Paused/Faulted、逾時/取消/drain/復原、身份及 hash、DAG；已發布配方 | native 不強制中斷；工控安全與硬即時獨立 |
| 18 通訊 | TCP wire、Modbus TCP 本機交握、Serial 模擬、MES HTTP durable outbox、OPC UA localhost 真實交握、持久化 ACK/去重/重送 | 實際 PLC/MES、現場信號映射、安全憑證及安全條件 BLOCKED |
| 19 禁止資料庫 | 無 DB runtime／ORM；產品資料 XML/TXT/CSV、影像、ZIP | 不導入資料庫 |
| 20 資料目錄 | ProgramData 獨立、ABI2 layout2、配置、Recipe、校正、模型、歷史、Log、Recovery | 正式 ACL、實際磁碟故障與清理需驗收 |
| 21 Recipe | Draft/Publish、不可變版本/hash、含 AI/OCR/校正資源包、比較、還原為新草稿、自動草稿衝突、取像與光源宣告 | 無舊格式自動遷移 |
| 22 結果完整性 | 工件/Frame/Trigger/Request、Recipe version/hash、Record/Manifest、CSV、影像、原子交易/復原 | 強制掉電、百萬筆、實機錯配 NOT_RUN/BLOCKED |
| 23 Log | 分類滾動 TXT、搜尋/有界讀取、稽核、失敗計數、管理員保留 | 真實長期增長、異常 OS 與診斷能力驗收 |
| 24 History | 篩選/串流分頁、結果、原圖、疊圖、歷史配方、重檢、事件時間軸 | 非量產重檢、不覆寫紀錄；過期校正與已裁切且無原圖的歷史可回顧，不可重檢；大規模資料驗收 |
| 25 品質 | 日良率、NG Pareto、量測摘要、SPC 規格/分組、Cp/Cpk/Pp/Ppk、CSV | 規格缺失或樣本不足不產假數值；客戶分布、MSA、節拍另驗 |
| 26 保留及備份 | 結果保留政策、完整資料根 ZIP、還原到新根、容量、自動備份條件、Log 保留、原圖/CSV 無損封存 | 封存非永久銷毀；保護 MES 未確認紀錄，已封存日禁止回填/整筆 purge；正式資料清除須授權 |
| 27 權限授權 | 本機帳號、角色、稽核/鎖定/逾時、P-256 離線授權及工具 | 私鑰安全、商用簽發、可信時間/撤銷、客戶正式授權未驗 |
| 28 資源效能 | SafeHandle、dispose、cancel、背景/有界工作、CPU/RAM/磁碟、短循環報告 | 不宣稱獨立 native RSS 或所有 queue/buffer pool 已最佳化；實際節拍/長期資源需按客戶驗收 |
| 29 測試 | Native CTest、Managed 真值與故障注入、UI smoke、歷史 ABI1/ABI2 10k | 版本相符證據見 TEST_MATRIX；真實 Designer、OS 重啟、百萬筆、獨立客戶樣本未驗 |
| 30 工具 | 固定依賴、build/test/UI/benchmark/publish/installer scripts、歷史自含式包與 installer compile | 最新 payload 須重新建立及驗證；不要求反覆 10k；乾淨 OS 實際安裝未驗 |
| 31 散布 | 依賴鎖定、授權文件/SBOM、DEVELOPMENT 標記 | Inno 商用授權、正式簽章、商標、全部第三方及模型權利 BLOCKED/PENDING |
| 32 階段 | 離線端到端能力及進階模組已實作 | 不把任何含實機、標準件或正式發行條件的 Phase 宣稱完成 |
| 33 續作 | 規格矩陣、TASKS/PROGRESS/HANDOFF、build/QA/操作文件、獨立證據 | 不在未隔離外層 repo 提交 |
| 34 品質 | 模組化、型別契約、失敗拒絕、資源釋放、實際編譯與回歸 | MainForm 整體規模與完整人工 code review 仍須審查；不宣稱零缺陷 |
| 35 優先序 | 安全/真實結果/資料完整性優先 | 未授權設備動作禁止 |
| 36 持續執行 | 以實作、測試及文件交接方式推進 | 尚未完成者保留精確原因，不能以報告冒充功能 |

## §13 分項界線

| 子節 | 實際功能 | 不可宣稱／剩餘 |
|---|---|---|
| 13.1 前處理 | 原生色彩、通道、亮度/對比/Gamma、Normalize、濾波、邊緣、閾值、形態學；原始 DN Histogram；獨立幾何影像變換 | 獨立 resize/rotate/flip/crop/affine/perspective 工程工具不直接作正式 DAG 空間變換；不得把變換後座標當原圖 |
| 13.2 區域 | Blob/connected components、輪廓、面積、周長、中心、bounding box、圓形度/矩形度/實心度/長寬比、孔洞及計數 | 完整可獨立編輯的輪廓階層、凸缺陷/多邊形近似工具與旋轉框等進階輸出不宜宣稱全覆蓋 |
| 13.3 定位 | 模板角度/尺度、ORB/SIFT + BF/FLANN、Homography、相位相關、ECC 平移與有界仿射、中心允收、平移 Fixture | ECC/特徵不是任意 affine Fixture；專用 fiducial 契約／實機未驗 |
| 13.4 量測 | Caliper/次像素、線/圓/橢圓擬合、雙圓內外徑/中心/壁厚、雙邊緣距離/角度/唯一交點、平面輪廓淨面積、允收 | 圓徑及同心指標為像素擬合非 GD&T 認證；雙邊緣及輪廓可用有效平面 mm/mm²；ROI 包含/排除不是完整向量布林量測；物理精度未驗 |
| 13.5 瑕疵 | 亮暗、Golden difference、Blob、色差、位置、方向、計數、尺寸、品質、AI 工具組合 | 各種材質、反光、刮傷、毛邊及客戶瑕疵檢出率不能由合成測試推論 |
| 13.6 文字 | QR/工業條碼、Tesseract OCR/OCV、序號/批號/字串、文字編輯距離、定位中心公差 | 文字差異不保證物理缺字原因；任意字型、語言模型與客戶樣本須驗證 |

