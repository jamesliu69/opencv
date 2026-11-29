# 已知缺項及風險

| ID | 現況與影響 | 狀態／處置 |
|---|---|---|
| K01 | ABI2 完整同版本報告已建立（HEAD b48fa91e：build/CTest/self-test、UI、10k×2、publish、installer 編譯）；ABI1 10k 修正版 PASS、初次 FAIL 原報告保留。歷史 `abi2-full-regression.txt` 間歇 FAIL（Journal rename 遇 Windows 暫時鎖未重試）已以 `RetryFileMutation` 修正並經 3 輪回歸 PASS | 已緩解：離線證據齊備；8h/24h、實機、乾淨 Windows 仍 NOT_RUN |
| K02 | Designer 結構已遷移，但未實際在 Visual Studio 開啟每個 Form、編輯/保存；多螢幕 DPI 與全部操作未驗收。本輪以 `DialogSizing` 讓所有對話框納入 1366×768 工作區（todo.md 最低解析度），UI 測試截圖改為先顯示再拍攝並逐張檢查含控制項內容（先前截圖只有標題列）；對話框放大上限設為所在螢幕工作區，移至其他螢幕後重設 | NOT_RUN：實際 VS、多螢幕 DPI 與螢幕閱讀器測試 |
| K03 | Runtime 僅單工件，原生呼叫取消屬協作邊界，非硬即時強制中斷。已加入儲存容量防護：低於 1 GiB 不取像並回 ERROR，取像後不足不回 OK，等級變化寫 Alarm；預警 5 GiB／不足 1 GiB 為開發預設值 | PENDING：隔離/取消與節拍驗收；容量門檻待產品確認 |
| K04 | 無正式相機 SDK、PLC/MES 產線整合及校正標準件 | BLOCKED：硬體、樣本、現場授權 |
| K05 | 已以正式格式 fixture 實測百萬筆（`scripts/scale-test.ps1`：1,000,000 筆結果＋百萬行日誌）。結果 Count 735 s；全量 Query、分頁與匯出 771–790 s（約 0.74–0.79 ms/筆）；範圍篩選 12.4 s；日誌 Count/Query 352/322 ms、匯出 2.7 s；取消 2 ms；峰值工作集 101 MB；功能檢查 PASS=18。該次於 K1M 隔離副本執行（base＋K1M 變更），報告已複製回主樹；合併後主樹僅以 250 筆分頁回歸（HistoryPagingVerification）驗證，未重跑百萬筆。文件未定義時間或記憶體預算，僅記錄實測、不宣稱符合。UI 歷史分頁成本隨篩選範圍總筆數成長；每日索引需改儲存格式（Layout 升級） | 已量測：預算與索引升級待產品決定；8h/24h soak（本輪依指示略過）、Windows 異常重啟、乾淨 Windows NOT_RUN |
| K06 | 已實作全資料根 ZIP 備份（manifest.xml 與逐檔 SHA-256、變動中檔案標記 volatile、無法納入者列 Skipped）、備份驗證、僅還原到與作用中資料根分離的新目錄、每日自動備份（`Config/Maintenance.xml`）、滾動 Log 清理與結果影像裁切（Manifest `pruned`）。稽核檔與 Recipes/Config/Licenses/Calibration/Recovery 不列入清理。清理逐層拒絕 reparse point（避免 junction 導向資料根外）；備份區分預期略過（鎖定檔、原子寫入暫存檔）與非預期略過（非預期略過會使備份不成功並列出問題）；舊備份保留清理只刪除 manifest 可驗證之應用程式備份。整筆檢測紀錄（Record.xml、CSV）到期刪除未開放，屬待決產品決策 | 已緩解（離線）：備份目的地限本機磁碟，異機媒體與實機還原演練 NOT_RUN |
| K07 | 已實作帳號與稽核分離：Users.xml version 2 只存帳號與稽核鏈頭/計數，稽核改為同目錄僅附加檔 `Users.audit.log`（SHA-256 雜湊鏈，可偵測中繼竄改、刪列與尾端截斷）、每筆附加 O(1)、DACL（SYSTEM 與 Administrators 完全控制、Authenticated Users 僅 Read＋AppendData）、v1→v2 自動遷移、`VerifyAuditIntegrity`、僅 Administrator 的 `CompactAudit`（維護視窗以 365 天呼叫）。非提升權限程序在僅 Modify 的目錄首次建立稽核檔曾被拒絕（會導致初始設定與登入失敗），已修正並以受限目錄回歸。10 萬筆實測：Load 0.125 ms、附加 6.5 ms、驗證 217 ms、匯出 379 ms、堆積增量 0.005 MB。雜湊鏈僅為完整性檢查，不宣稱絕對不可竄改 | 已緩解（離線）：以標準使用者實測僅附加、ACL 還原失敗需提升權限才能重現，皆 NOT_RUN |
| K08 | 已實作 SPC 規格輸入：主從式固定控件對話框，每 Recipe 一份 XML（`Config/Specifications/<recipeId>.xml`），上下限、量測條件與三項確認旗標，子組 None/ByLot/ByTimeWindow 由工程師明確指定；規格餵入 Analyze 與品質報告。單邊規格可保存但不計算 Cp/Cpk（需上下限齊備）。管制圖僅輸出數據與 CSV，無圖形化即時管制與警示 | 已緩解（離線）：完整 Quality Mode 仍 PENDING |
| K09 | 離線授權沒有可信時間/遠端撤銷；正式發行需要私有簽發流程、簽章、商用公鑰 | PENDING |
| K10 | 上游 source pin 是 OpenCV 5.x 開發基線，不能當成已驗證商用穩定版本 | PENDING：固定基線及回歸 |
| K11 | 產品私有獨立 Git 隔離須由主代理確認 | PENDING：由主代理處理，禁止自行修改外層 Git |
| K12 | 正式簽發、公鑰與實際客戶 License.xml 交付程序未驗收 | PENDING：只由授權方安全簽發，私鑰不得封裝 |
| K13 | 已實作 Recipe 校正綁定（`<Calibration id version/>`，發布與載入 fail-closed，金樣本與候選皆先去畸變）、校正公制尺度與夾具原點、TemplateLocation/Caliper 並陳 mm 與夾具座標；公制換算非有限值回 ERROR。公制合理邊界（尺度 1e-9–1e3 mm/px、標件長度與實測像素 ≤1e9、夾具原點 ≤1e6 px）為工程預設。已具備原生圓（放射取樣）與線（線帶取樣）次像素邊緣取樣及擬合原語（合成抗鋸齒影像誤差 <0.1 px、<0.001°，不等同實機精度），尚未整合為 Recipe 工具。每工具多 ROI 已實作（亮度/暗點/金樣本差異/影像品質/QR，AND 語意；Caliper 與模板定位不支援；ROI 僅矩形，尚無旋轉/多邊形 ROI、排除區域與 Undo/Redo）。仍缺：進階幾何量測工具（直徑/角度/同心度等）、DAG、OCR、AI、多相機；mm 僅為尺度換算，未經實機校正標準件驗證 | PENDING：其餘項目與邊界值確認；實機 BLOCKED |
| K16 | 自我測試框架：任一檢查若在主執行緒建立 WinForms 控件，會安裝 WindowsFormsSynchronizationContext，使後續 await 續體永久等待（本輪 K13 測試曾令 Modbus 檢查卡死逾 15 分鐘） | 已緩解：每個 Check 重置 SynchronizationContext，並加入看門狗（20 分鐘＋5 ms×cycles 逾時即記 FAIL 並 exit 2）；自我測試不得在主執行緒建立 Form |

| K14 | Inno Setup 6.7.1 編譯器顯示 Non-commercial use only；完整產品 installer 已以真實 payload 編譯 PASS（NotSigned、39.8 MB），但尚未實際安裝/升級/卸載 | BLOCKED 商用授權；產品安裝/升級/卸載/乾淨 Windows NOT_RUN |
| K15 | 實際新手 10 分鐘操作與完整 ABI2 UI 尚無對應驗收 | NOT_RUN／PENDING |

無法由本輪文件調查判斷所有缺陷已清除。未提供 FAIL 證據的項目不任意填 FAIL，亦不填 PASS。
