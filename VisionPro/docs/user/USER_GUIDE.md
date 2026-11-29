# 操作手冊（離線 Alpha）

## 啟動與帳號

解壓已驗證的 VisionPro-DEVELOPMENT-Windows-x64.zip 至可執行的本機目錄，保留 DLL、examples、recipe-schema.xsd；執行 VisionPro.exe。預設資料根為 %ProgramData%\VisionPro，須有必要讀寫權限。首次使用建立管理員（無預設密碼，至少 12 字元），再登入。正式授權版須由授權方提供已簽章 License.xml，置於資料根 Licenses；Alpha 不代表正式商業授權。F11 全螢幕、Esc 返回，主窗預設最大化。若登入失敗/權限到期，重新登入並由管理員核對帳號狀態，不刪除 Users.xml 以繞過驗證。

## 工程設定

1. 建立新配方，輸入產品及料號；載入測試影像。GoldenDifference/模板工具需標準樣本，其他工具依功能而定。
2. 新增工具、選擇類型，設定門檻/面積/件數/允收範圍等；左鍵拖曳 ROI、滾輪縮放、右鍵平移；亦可設定全圖。
3. 工具順序依畫面由上而下。亮/暗區、GoldenDifference、ImageQuality、QR、TemplateLocation、Caliper 依各自參數設定。8-bit 與 16-bit 原始門檻不同；Caliper 結果為 pixel，不宣稱實際微米精度。校正頁可選 5–100 張不同角度/距離棋盤圖，輸入內角點欄列、方格尺寸，求解後核對角點及整體/逐張 RMS、設定有效期並發布；同尺寸 8-bit 圖可去畸變預覽。校正尚未套用至正式 Recipe 量測，RMS 不是實物精度。
4. 執行預覽，核對原圖、疊圖、量測、判定及錯誤。預覽不等同正式量產或客戶驗收。
5. 儲存草稿，再由有發布權限者發佈；已發布版本不可改寫。匯出已發布 .vrecipe，匯入新草稿；舊版本還原成草稿，重新驗證/發布。

快速精靈：產品與標準樣本 → 缺陷/ROI → 良品/不良品訓練資料夾 → 手動參數 → 獨立驗證 → 確認草稿。不得重複使用同一影像於 Golden、訓練及驗證；參數變更後換新獨立驗證集。規則式建議不是 AI 模型訓練。

## 離線生產與模擬

選擇已發布配方，設定序號或前綴、批號及逾時秒數，執行單張或有限資料夾批次。記錄離線來源、Frame/Trigger/RequestId、像素格式、尺寸與 stride；暫停在當前工件完成後生效，繼續後才接收下一工件。使用停止批次取消未完成工作；不可把取消/ERROR/TIMEOUT 當作 OK。Faulted 時先核對原因與磁碟/資料狀態，修復後按異常復原。禁止啟動未獲授權的真實設備；目前沒有正式實機連接器。

TCP 離線模擬：選擇來源資料夾、埠 0（自動分配）或指定合法埠，啟動本機服務；選影像、輸入序號/批號、產生新 Request ID，使用 Status/Inspect/原樣重試/ResultAck。實際監聽僅 loopback；同一 ID 重試不可更改原請求內容。完成後停止服務並關閉視窗。

Modbus TCP 模擬：使用已發布配方與本機影像，啟動 localhost 服務，確認實際 port、序號與暫存器狀態，執行 Trigger/ResultAck。未 ACK、重複或錯序不應重跑；同一 journal 固定 station/recipe scope。此為限定離線模擬，不連實體 PLC；最新 ABI2 整體驗收待補。

## 歷史、備份、故障

History 可按日期、序號、批號與結果篩選；選取資料列顯示結果/原始圖及詳細工具/量測；CSV 匯出使用當前篩選。備份檢測資料 ZIP 需要相應權限，儲存至獨立目的地並保留原件。ZIP 涵蓋 Results，不能代替完整資料根備份。管理員還原入口選 ZIP 與上層資料夾，驗證後建立新獨立目錄，不覆寫或切換現行 Results。品質匯出採目前套用篩選，輸出日良率/NG Pareto/量測摘要等 CSV；未建立規格或合理分組時不產假 Cpk/Ppk，尚無完整 SPC 設定 UI。LogViewer 支援分類、時間/關鍵字及有界搜尋。最新 ABI2 整體操作仍待驗收。不要人工修改 Record/Manifest/CSV、License 或刪除 _pending/_recovery。

開發版安裝器腳本將程式放在 Program Files\VisionPro Development，資料根仍為 ProgramData；不包含私鑰簽發工具，解除安裝保留資料。尚未完成產品實際安裝與商用 Inno 授權，不能當正式安裝包。

診斷優先保留 Logs/Application、Inspection、Alarm、Communication 等 TXT、RequestId、Recipe ID/version/hash、影像及錯誤時間；通知管理員。若無法寫入必要資料，停止接受工件，修復後受控復原。長時間運行、百萬筆、實機及商業發行仍未驗收；參考 [已知缺項](../qa/KNOWN_ISSUES.md)。
