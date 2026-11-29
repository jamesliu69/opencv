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
| ADR-009 | 本機權限與離線簽章 | 無預設密碼、角色、閒置失效、PBKDF2；編譯內建 DER 公鑰，簽發工具獨立。離線簽章非可信時間/撤銷機制 |
| ADR-010 | Serilog 診斷與正式結果分流 | TXT rolling/bounded async；正式記錄、稽核需獨立提交，不能用診斷 Log 代替結果 |
| ADR-011 | SPC 明確條件 | 依 Recipe/Tool/measurement/unit 分組；需上下限、樣本數、合理 subgroup 與條件確認，缺項回傳理由，不填假數值 |
| ADR-012 | 上游唯讀及商用隔離 | 保留本機工作分支；正式產品獨立私有 repository/發行通道仍 PENDING；禁止向官方 OpenCV 發送 AI 內容或 push |

新增決策：棋盤校正保存不可變 XML 版本，僅同尺寸 8-bit 去畸變預覽；正式量測校正尚未接入。安裝器專用 Program Files 路徑，保留 ProgramData；僅允許已驗證 DEVELOPMENT 包，商用 Inno 授權待確認。

建置版本完整值以 build-lock.json、global.json 及 packages.lock.json 為準。MSVC toolset 14.52.37025、compiler 19.52.37029.0、Windows SDK 10.0.26100.0、CMake 4.3.1、Ninja 1.13.0.git.kitware.jobserver-pipe-1。任何升版應先回歸 ABI、正確性、效能及授權。
