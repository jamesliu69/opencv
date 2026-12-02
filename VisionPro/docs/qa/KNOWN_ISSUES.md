# 已知缺項及風險

| ID | 現況／邊界 | 處置 |
|---|---|---|
| K01 | ABI2 完整同版本報告已建立（HEAD b48fa91e：build/CTest/self-test、UI、10k×2、publish、installer 編譯）；ABI1 10k 修正版 PASS、初次 FAIL 原報告保留。歷史 `abi2-full-regression.txt` 間歇 FAIL（Journal rename 遇 Windows 暫時鎖未重試）已以 `RetryFileMutation` 修正並經 3 輪回歸 PASS | 已緩解：離線證據齊備；8h/24h、實機、乾淨 Windows 仍 NOT_RUN |
| K02 | Designer 結構已遷移，但未實際在 Visual Studio 開啟每個 Form、編輯/保存。工作台啟動無框全螢幕，工程設定跟隨父窗螢幕展開，對話框上限依實際螢幕工作區設定。UI 自動化走本機可用螢幕及相對尺寸，截圖先顯示控制項再拍攝。現場螢幕、跨螢幕 DPI 與全部人工操作仍待驗收 | NOT_RUN：現場螢幕、實際 VS、跨螢幕 DPI 與螢幕閱讀器測試 |
| K03 | Runtime 僅單工件，原生呼叫取消屬協作邊界，非硬即時強制中斷。已加入儲存容量防護：低於 1 GiB 不取像並回 ERROR，取像後不足不回 OK，等級變化寫 Alarm；預警 5 GiB／不足 1 GiB 為開發預設值 | PENDING：隔離/取消與節拍驗收；容量門檻待產品確認 |
| K04 | 無正式相機 SDK、PLC/MES 產線整合及校正標準件 | BLOCKED：硬體、樣本、現場授權 |
| K05 | 已以正式格式 fixture 實測百萬筆（`scripts/scale-test.ps1`：1,000,000 筆結果＋百萬行日誌）。結果 Count 735 s；全量 Query、分頁與匯出 771–790 s（約 0.74–0.79 ms/筆）；範圍篩選 12.4 s；日誌 Count/Query 352/322 ms、匯出 2.7 s；取消 2 ms；峰值工作集 101 MB；功能檢查 PASS=18。該次於 K1M 隔離副本執行（base＋K1M 變更），報告已複製回主樹；合併後主樹僅以 250 筆分頁回歸（HistoryPagingVerification）驗證，未重跑百萬筆。文件未定義時間或記憶體預算，僅記錄實測、不宣稱符合。UI 歷史分頁成本隨篩選範圍總筆數成長；每日索引需改儲存格式（Layout 升級） | 已量測：預算與索引升級待產品決定；8h/24h soak（本輪依指示略過）、Windows 異常重啟、乾淨 Windows NOT_RUN |
| K06 | 完整資料根 ZIP／SHA、隔離驗證與原子還原、自動備份容量 gate、Log 保留及原圖/CSV 無損封存；不自動刪除舊備份，不提供直刪影像入口。已存在的 pruned 紀錄保留歷史狀態且缺原圖不得重檢。2026-12-02 審查修復：Results 備份逐層拒絕重新解析點並只接受已知版面、`DaySeal.txt` 持久封存標記（不一致即停止寫入）、還原解壓總量上限 100 GiB 與至少 1 GiB 可用空間、破壞性操作寫 Application Log 摘要與逐筆稽核、整筆清除以套用當下日期重算預覽。儲存路徑任一元件含 `~` 一律拒絕（保守的 8.3 短名防護，名稱本身含 `~` 的合法路徑也會被拒） | 離線功能以最新報告為準；實機與異機還原演練 NOT_RUN |
| K07 | 已實作帳號與稽核分離：Users.xml version 2 只存帳號與稽核鏈頭/計數，稽核改為同目錄僅附加檔 `Users.audit.log`（SHA-256 雜湊鏈，可偵測中繼竄改、刪列與尾端截斷）、每筆附加 O(1)、DACL（SYSTEM 與 Administrators 完全控制、Authenticated Users 僅 Read＋AppendData）、v1→v2 自動遷移、`VerifyAuditIntegrity`、僅 Administrator 的 `CompactAudit`（維護視窗以 365 天呼叫）。非提升權限程序在僅 Modify 的目錄首次建立稽核檔曾被拒絕（會導致初始設定與登入失敗），已修正並以受限目錄回歸。10 萬筆實測：Load 0.125 ms、附加 6.5 ms、驗證 217 ms、匯出 379 ms、堆積增量 0.005 MB。雜湊鏈僅為完整性檢查，不宣稱絕對不可竄改 | 已緩解（離線）：以標準使用者實測僅附加、ACL 還原失敗需提升權限才能重現，皆 NOT_RUN |
| K08 | 已實作 SPC 規格輸入：主從式固定控件對話框，每 Recipe 一份 XML（`Config/Specifications/<recipeId>.xml`），上下限、量測條件與三項確認旗標，子組 None/ByLot/ByTimeWindow 由工程師明確指定；規格餵入 Analyze 與品質報告。單邊規格可保存但不計算 Cp/Cpk（需上下限齊備）。管制圖僅輸出數據與 CSV，無圖形化即時管制與警示 | 已緩解（離線）：完整 Quality Mode 仍 PENDING |
| K09 | 離線授權沒有可信時間/遠端撤銷；正式發行需要私有簽發流程、簽章、商用公鑰 | PENDING |
| K10 | 上游 source pin 是 OpenCV 5.x 開發基線，不能當成已驗證商用穩定版本 | PENDING：固定基線及回歸 |
| K11 | 產品位於外層 OpenCV repository，origin 已確認 PUBLIC | BLOCKED：獨立私有 Git 隔離尚未確定；不得公開推送產品 |
| K12 | 正式簽發、公鑰與實際客戶 License.xml 交付程序未驗收 | PENDING：只由授權方安全簽發，私鑰不得封裝 |
| K13 | 已實作 Recipe 校正綁定（`<Calibration id version/>`，發布與載入 fail-closed，金樣本與候選皆先去畸變）、校正公制尺度與夾具原點、TemplateLocation/Caliper 並陳 mm 與夾具座標；公制換算非有限值回 ERROR。公制合理邊界（尺度 1e-9–1e3 mm/px、標件長度與實測像素 ≤1e9、夾具原點 ≤1e6 px）為工程預設。已具備原生圓（放射取樣）與線（線帶取樣）次像素邊緣取樣及擬合原語（合成抗鋸齒影像誤差 <0.1 px、<0.001°，不等同實機精度），尚未整合為 Recipe 工具。每工具多 ROI 已實作（亮度/暗點/金樣本差異/影像品質/QR，AND 語意；Caliper 與模板定位不支援；ROI 僅矩形，尚無旋轉/多邊形 ROI、排除區域與 Undo/Redo）。已整合進階幾何量測、DAG、OCR、AI 與離線多相機群組；mm 僅為尺度換算，未經實機校正標準件驗證 | PENDING：其餘項目與邊界值確認；實機 BLOCKED |
| K16 | 自我測試框架：任一檢查若在主執行緒建立 WinForms 控件，會安裝 WindowsFormsSynchronizationContext，使後續 await 續體永久等待（本輪 K13 測試曾令 Modbus 檢查卡死逾 15 分鐘） | 已緩解：每個 Check 重置 SynchronizationContext，並加入看門狗（20 分鐘＋5 ms×cycles 逾時即記 FAIL 並 exit 2）；自我測試不得在主執行緒建立 Form |
| K17 | 啟動直接以 `user` 進入。新安裝的管理員密碼為空，任何能操作該機的人都可從主畫面切換為管理員。已設定的管理員密碼會在切換時驗證；切換的錯誤密碼與登入共用失敗計數與鎖定（5 次、5 分鐘） | DEVELOPMENT 便利行為；商用／客戶部署前須由負責人確認是否還原為強制首次設定密碼（或首次登入強制改密），並同步調整 G6 定義 |
| K18 | `Config/Users.xml`（帳號、角色、密碼雜湊）位於安裝器授予 `users-modify` 的資料根，無專屬 DACL；原子寫入只保護交易一致性，不阻擋能寫入該目錄的本機 Windows 使用者直接改角色或雜湊後登入（稽核檔 `Users.audit.log` 有專屬 DACL，`Users.xml` 沒有）。以標準使用者實測 NOT_RUN | PENDING：產品決策——(a) 明定「能寫入資料根的本機使用者即受信任」並文件化；(b) `Users.xml` 僅管理員可寫、帳號管理需提升權限；(c) 安裝器建立專屬 OS 群組 |
| K19 | 資料根路徑過長時，深層檔案（接近 MAX_PATH 260 字元）開啟失敗（Win32 error 3）：於隔離副本的深層 Temp 路徑執行 100 循環自我測試時 5 個稽核檔開啟失敗，改用較短報告路徑後通過。預設 `%ProgramData%\VisionPro` 不受影響 | PENDING：未啟用長路徑支援（資訊清單 longPathAware 與系統設定）；資料根應設於路徑長度充裕的位置 |
| K20 | 發行封裝體積：2026-12-02 的 self-contained payload 另含 `x86\` 目錄的 tesseract/leptonica（約 5.7 MB，x64 產品不需）、14 種語系的 WinForms 附屬資源組件（約 8.95 MB）、`onnxruntime.lib` 與 `packages.lock.json` 等非執行期檔案；Setup.exe 53.3 MB、ZIP 76.1 MB | PENDING：不影響功能；發行前決定是否以 csproj 設定排除 x86 原生檔與未使用語系資源，並從 payload 移除開發期檔案 |

非所有缺陷均已排除。未執行驗收不填 PASS；所有剩餘功能見 [需求矩陣](../development/REQUIREMENTS_MATRIX.md)。
