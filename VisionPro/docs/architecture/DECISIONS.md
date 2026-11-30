# 架構決策記錄

下列為當前程式碼及 `todo.md` 所反映的決策，不等同商用驗收。

| ID | 決策 | 理由與取捨 |
|---|---|---|
| ADR-001 | C# WinForms net10.0-windows / x64；SDK 11.0.100 | SDK 與 target 分離，global.json 禁止 roll-forward；runtime 10.0.15。乾淨環境尚 NOT_RUN |
| ADR-002 | 原生 C++ OpenCV C ABI v2 | 不採 OpenCvSharp/Emgu；保留位元深度、實際 decode metadata、stride、所有權與例外邊界；OpenCV 5.2.0 source pin b38a5ae71e482a33c288d66edd2a41945cb4ece4 |
| ADR-003 | 單一模組化 App | 先完成端到端離線流程；不提前建立大量空專案或 DAG |
| ADR-004 | 固定 WinForms Designer | 位置、控制項、資源與行為分離；動態資料列、ROI 繪製合法。實際 VS Designer 驗收 NOT_RUN |
| ADR-005 | XML/TXT/CSV，無資料庫 | 原子目錄/檔案、唯一 RequestId、清單雜湊、日分區 CSV；舊 DB/JSON 不作相容遷移 |
| ADR-006 | 不可變 Recipe 發布 | 正式執行綁定版本與 SHA-256；匯入為新草稿、還原不覆寫歷史 |
| ADR-007 | 單工件 Runtime fail-closed、pause boundary | Busy/Faulted 不接受新工件；持久化失敗不得發正常結果；硬體交握尚未驗收 |
| ADR-008 | TCP/Modbus 僅 loopback | 8192 byte 訊息上限、版本、RequestId、重試及 ACK；持久化 journal XML，原始 wire payload 可作編碼後證據；Modbus 模擬限定 MBAP/0x03/0x06/0x10、序號/ACK，不提供實機通用 driver |
| ADR-009 | 本機權限與離線簽章 | 每次啟動以內建 `user`（操作員）進入。新建 `admin` 使用空密碼，已設定時切換才提示，帳號管理可將管理員密碼重設為空。管理員工作階段閒置失效時回到 `user`。帳號密碼以 PBKDF2 保存，離線簽章公鑰內建 DER，簽發工具獨立。離線簽章未提供可信時間或撤銷機制 |
| ADR-010 | Serilog 診斷與正式結果分流 | TXT rolling/bounded async；正式記錄、稽核需獨立提交，不能用診斷 Log 代替結果 |
| ADR-011 | SPC 明確條件 | 依 Recipe/Tool/measurement/unit 分組；需上下限、樣本數、合理 subgroup 與條件確認，缺項回傳理由，不填假數值 |
| ADR-012 | 上游唯讀及商用隔離 | 保留本機工作分支；正式產品獨立私有 repository/發行通道仍 PENDING；禁止向官方 OpenCV 發送 AI 內容或 push |
| ADR-013 | 校正以版本參照綁定 Recipe | `<Calibration id version/>` 在發布與載入時解析，失敗即拒絕；金樣本與候選走同一去畸變路徑，避免「原始金樣本比對去畸變候選」；px 門檻不變，mm 與夾具座標只並陳，不宣稱實際量測精度 |
| ADR-014 | 保留清理不刪檢測紀錄 | 每筆結果目錄是 Manifest 驗證的原子單元；原圖與 CSV 採無損封存，禁止直接裁切；既有 `pruned` 只作歷史狀態，Record.xml 與原始 SHA 不改寫；稽核檔另由稽核壓縮處理。整筆紀錄到期刪除屬待決產品決策 |
| ADR-015 | 儲存容量 fail-closed | 低於不足門檻不取像並回 ERROR，取像後不足不採計 OK；等級變化寫 Alarm。預警 5 GiB／不足 1 GiB 為開發預設，待產品確認 |
| ADR-016 | 稽核為僅附加雜湊鏈檔 | `Users.xml` version 2 只存帳號與鏈結頭；`Users.audit.log` 每行以 SHA-256 連結前一行，附加成本不隨筆數成長；完整性檢查可偵測竄改與截斷，不宣稱絕對不可竄改。DACL 僅 SYSTEM 與 Administrators 完全控制，其餘唯讀加附加 |
| ADR-017 | SPC 規格為工程師輸入的 XML | 每 Recipe 一份 `Config/Specifications/<recipeId>.xml`；子組方式由工程師明確指定，不自動猜測；缺上下限或未確認條件時 Cpk 標為不可用並附原因 |
| ADR-018 | 每工具多 ROI 採 AND 語意、單一 ROI 位元組不變 | 每個 ROI 個別套用工具限制、全部通過才 OK；多 ROI 才寫 SchemaVersion 2 `<Regions>`，單一 ROI 配方 XML 與 hash 不變；Caliper 與 TemplateLocation 本版拒絕多 ROI；量測名稱僅在多 ROI 時加 `[ROI n]` 後綴；原生層不改，Findings 與疊圖一律全影像座標 |

校正決策：棋盤校正保存不可變 XML 版本，可附公制尺度與夾具原點，由 Recipe 以版本參照綁定（ADR-013）。安裝器專用 Program Files 路徑，保留 ProgramData；僅允許已驗證 DEVELOPMENT 包，商用 Inno 授權待確認。

建置版本完整值以 build-lock.json、global.json 及 packages.lock.json 為準。MSVC toolset 14.52.37025、compiler 19.52.37029.0、Windows SDK 10.0.26100.0、CMake 4.3.1（Kitware 獨立版，位於 `.build/tool-cache`）、Ninja 1.13.0.git.kitware.jobserver-pipe-1（`.build/tool-cache/ninja-src`）。此二 pin 與現有 `.build/opencv`、`.build/native` 快取的工具鏈一致，不採用 VS 2026 內附版（`4.3.1-msvc1`、`1.13.2`）；`build-windows.ps1` 會在 PATH 缺少釘選工具時自動加入 tool-cache 目錄。任何升版應先回歸 ABI、正確性、效能及授權。
