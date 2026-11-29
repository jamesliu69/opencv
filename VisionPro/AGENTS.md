# VisionPro 開發規範

本產品目錄須依外層 AGENTS.md、AI_POLICY.md 與 todo.md；官方 opencv/opencv 一律唯讀。不得擅自 push、merge、commit 至公開上游、發布客戶資料或專有程式碼。產品私有獨立 Git 隔離由負責人確認；不要自行改外層 Git、reset、clean 或覆寫未提交工作。

- .NET 10 Windows x64 WinForms、SDK 及 OpenCV C++ ABI 依 build-lock.json；現行 native ABI 2，保留 SafeHandle、影像精度、stride、所有權及 Frame correlation。禁止 C# OpenCV wrapper、任何資料庫/ORM、舊格式相容路徑（除使用者明確指定）。
- 固定 UI 控件僅在 .Designer.cs 初始化，資源在 .resx，行為在 .cs；允許動態資料與 ROI 繪圖。實際 Visual Studio Designer 驗收與 runtime smoke 分開。
- XML/TXT/CSV UTF-8、InvariantCulture、ISO 8601；XML 禁 DTD/外部實體。正式結果依 RequestId、Recipe 版本、來源/Frame metadata 與 SHA-256 追溯；原子提交、失敗停止、受控復原，不能將未檢測結果當 OK。保留 pending/recovery 及歷史失敗證據。
- 單工件 Runtime、取消/逾時及暫停邊界、資源生命週期及權限門控需完整。實體 I/O/PLC/相機/馬達等操作需明確授權；目前 Modbus/TCP 測試限 localhost。
- 預設資料根 %ProgramData%\VisionPro；產品程式與客戶資料分離。安裝/解除安裝不得覆寫或刪除客戶資料；不得封裝 LicenseIssuer、私鑰、客戶影像或帳號資料。
- 修改前讀 HANDOFF/TASKS、git status、現行程式與報告。完成後使用 scripts/build.ps1/test.ps1 等驗證實際變更，保留原始證據；失敗不得降低 pin/驗收條件。只在對應版本實際通過時標 PASS，未執行 NOT_RUN，缺條件 BLOCKED。`scripts/build.ps1` 受上層 `.gitignore` 的 `build*` 規則忽略，提交時須 `git add -f scripts/build.ps1`。
- 開發包只允許 DEVELOPMENT/UNSIGNED 標示。百萬筆、實機、乾淨 Windows、VS Designer、新手操作、商用授權及客戶驗收未通過不得宣稱正式版。Inno Setup 非商業授權提示須處理。依使用者最新指令，功能完整性優先；固定長時間 soak 不列必要 gate。
- 以外層 todo.md 全部條目為需求；不得只交架構或單項 demo。所有新工具須接 Recipe/XML/XSD、固定 Designer、Runtime、錯誤判定、結果及真值測試；限制與適用範圍須明示。未授權實機一律不連線、不觸發、不寫 PLC/I/O。使用獨立短回歸，保留歷史失敗；不可把較早 build/10k/installer 報告套到新工作樹。未要求不得 commit/push/merge。
