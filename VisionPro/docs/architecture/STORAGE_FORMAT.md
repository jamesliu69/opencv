# 檔案儲存契約（當前實作）

資料根為 `%ProgramData%\VisionPro`（Program.cs CommonApplicationData）；正式資料與程式安裝目錄分離。下列是實際布局，不是 todo.md 的理想目錄假設。

```text
VisionPro/
  Config/Users.xml
  Config/Users.xml.lock.txt
  Config/Users.audit.log
  Config/Specifications/<recipeId:N>.xml
  Config/Maintenance.xml
  Recipes/drafts/<recipeId:N>.xml
  Recipes/published/<recipeId:N>/<version:D8>.xml
  Calibration/<calibrationId:N>/<version>.xml
  Backup/VisionPro-data-<yyyyMMdd>.zip
  Results/Layout.txt
  Results/Storage.lock
  Results/_index/<id前兩碼>/<requestId:N>.txt
  Results/_pending/<requestId:N>/Journal.txt
  Results/_recovery/
  Results/YYYY/MM/DD/Inspection.csv
  Results/YYYY/MM/DD/Measurements.csv
  Results/YYYY/MM/DD/<Status>/<UTC ticks D19>-<requestId:N>/
      Record.xml
      Manifest.xml
      Inspection.csv
      Measurements.csv
      Source.png|Source.jpg|Source.bmp|Source.tiff|Source.bin
      Overlay.png
  Recovery/Requests/<requestId:N>.xml
  Recovery/Modbus/<station/recipe scope>/
  Logs/<Category>/<Category>-<rolling date>.txt
  Licenses/License.xml
```

影像檔及疊圖視本次結果實際存在而保存。RecordId 與 RequestId 在當前結果格式以同一唯一識別關聯。日分區使用 UTC；查詢/UI 日期可按本機時區解讀。ABI2 Record.xml 保存 CameraId、TriggerId、可選 Frame（FrameId、RequestId 關聯、時間、像素格式、尺寸、stride）；FrameId 寫入 CSV。Mono8/Mono16/Bgr24/Bgr48 是實際 native 解碼格式（alpha 移除後），不是實體相機 metadata。無有效 frame 時不偽造。

**錯誤碼**：`Record.xml` 的紀錄與每個工具在 `Detail` 之後可帶選擇性 `<ErrorCode>`，只在有值時寫入；舊紀錄（無此元素）照常載入，重新輸出的 XML 與 CSV 位元組不變。代碼為封閉集：`TIMEOUT`（超過時限，狀態 TIMEOUT）、`CANCELLED`（呼叫端取消，狀態 NOT_INSPECTED）、`TOOL_ERROR`（工具步驟擲回例外或回報失敗）、`ACQUISITION_ERROR`（取像失敗）、`RECIPE_ERROR`（任何工具執行前的配方／校正／前處理／流程準備失效）、`DISK_SPACE`（判定後因空間不足降級）、`INTERNAL_ERROR`（其餘未預期例外）；後五者的狀態為 ERROR。紀錄的代碼等於第一個帶代碼工具的代碼；正常 OK、NG 與未執行的 NOT_INSPECTED 不帶代碼。`Inspection.csv` 的 `ErrorCode` 欄輸出此值（無值為空），載入時驗證代碼屬封閉集且與狀態相符。持久化失敗會使 Runtime 進入 Faulted 並拒絕新工件，不產生帶代碼的紀錄。

**Recipe**：RecipeXml XML envelope 含配方 payload、工具參數、可選 Base64 GoldenSample、SHA-256；以 `recipe-schema.xsd` 驗證結構。保存草稿使用暫存、Flush、替換並留 .bak；發布單調版本、不可覆寫，匯出 .vrecipe 為 XML，匯入建立新 Recipe/Tool GUID。舊 JSON 格式不作正式相容路徑。

工具內多步前處理、自動 ROI 或候選面積上限以配方 XML v3 保存，包含每步運算、參數、順序及基準圖是否同步處理。v1 單 ROI 與 v2 多 ROI 配方可沿原格式讀寫。

批次計畫和摘要保存於 `ProductionBatches/<BatchId>/`，並納入全資料根備份。開批先寫 `Plan.xml`，固定批次識別、發布配方版本及雜湊、預定工件序號和 RequestId。結批從 `Results` 核對已提交的工件後寫入 `Closure.xml`，記錄完成、操作停止或故障及各狀態件數。只有 `Plan.xml` 代表尚未結批。

**校正**：Calibration XML envelope 內含模型、每張樣本檔名/SHA-256/重投影誤差、建立及到期時間、版本；原圖不內嵌。不可變版本以雜湊驗證；payload `format` 維持 1，另含兩個選擇性元素：`<MetricScale>`（`MillimetersPerPixel`、`KnownLengthMillimeters`、`MeasuredLengthPixels`、選擇性 `Note`）與 `<FixtureFrame>`（`OriginXPixels`、`OriginYPixels`、選擇性 `Note`）。SHA-256 涵蓋這些元素。

Recipe payload 在所有工具皆為單一 ROI 時維持 SchemaVersion 1（XML 位元組與 hash 不變）；任一工具含 2 個以上 ROI 時整份 payload 寫成 SchemaVersion 2，該工具以 `<Regions><Region/>…</Regions>`（依序 2–64 個）取代 `<Region>`，兩者不得並存；讀取器接受 1/2，v2 必須至少含一個多 ROI 工具，且不得默默只取第一個 ROI。payload 另以選擇性 `<Calibration id="N 格式 GUID" version="整數"/>` 參照校正版本；草稿可帶參照，發布時必須解析成功且版本於效期內，否則拒絕；載入已發布配方時同樣 fail-closed。綁定後 Runtime 對候選影像與 GoldenSample 皆先去畸變再執行全部工具（只允許同尺寸 8-bit）；過期、未生效、尺寸或位元深度不符時該次檢測為 ERROR，不回 OK。TemplateLocation 與 Caliper 的量測在 px 之外並陳 mm 與夾具座標（=(像素−原點)×尺度，Y 向下），OK/NG 門檻仍以 px 判定。持久化的 Source 為原始影格、Overlay 為去畸變後幾何，對齊顯示需以配方綁定的校正重建。mm 值只是尺度換算，不代表微米級實際量測精度。

**結果**：ResultRepository 以檔案鎖及程序內 gate 序列化交易。先在 _pending 內寫 Journal、Record/影像/CSV 及 SHA-256 manifest；發布索引及目錄、日 CSV；中斷啟動依 journal 回復或隔離。Record.xml 及逐工件檔案為真值，日 CSV 可重建，不可人工修改 CSV 取代結果。重複 RequestId 被拒絕。空間不足（影像估算加 64 MiB 保留量）拒絕寫入；不可據此推論已驗收實際磁碟耗盡。

```csv
RecordId,Timestamp,SerialNumber,LotNumber,CameraId,FrameId,RequestId,RecipeId,RecipeVersion,RecipeHash,Result,CycleTimeMs,DefectCount,ErrorCode,ImagePath,Detail,Actor,Machine,Algorithm,Source,SourceHash,TriggerId,FrameTimestamp,PixelFormat,Width,Height,Stride
```
```csv
RecordId,ToolId,ToolName,ToolVersion,Measurement,Value,Unit,LowerLimit,UpperLimit,Result
```
CSV 以 UTF-8、InvariantCulture 數值及 ISO 8601 時間、正確引號轉義；缺少明確規格不可假造上下限。Results/Layout.txt 識別 `VisionPro.Results/2`，Record.xml format=2。舊 layout 1 不相容且拒絕載入，不自動遷移或刪除；保留舊資料及獨立備份。檔案驗證可用 ResultRepository.CheckHealth；Results 備份僅接受已知的 Results/2 版面，拒絕重新解析點（junction／符號連結）及未知項目，逐檔串流 SHA-256；備份 ZIP 含 BackupManifest.xml 並重新 SHA-256 驗證，備份與還原皆須管理員授權；Restore 僅輸出獨立新目錄（目的地及其現存祖先不得為重新解析點），先寫入暫存目錄並通過 CheckHealth 後才發布；Results 與完整資料根還原的解壓總量上限為 100 GiB，並須保留至少 1 GiB 可用空間，逐段驗證實際解壓長度與雜湊；History 已提供管理員入口，不直接覆蓋生產根，也不等於完整資料根還原；全資料根備份見下方「維護設定」與「全資料根 ZIP 備份清單」。

### 原圖／CSV 無損封存與歷史影像狀態

每筆結果 Manifest 保留來源影像及疊圖原始 SHA-256。現行保留政策由 `Config/ArtifactRetention.xml` 保存；管理員確認預覽後使用無損 ZIP 封存，先驗證封存內容再處理重複實體副本，回讀仍驗證原始 SHA-256。不提供直接裁切或到期刪除歷史影像的入口。未確認 MES、受保護紀錄及已封存日期的禁止回填／整筆清除限制仍有效。

封存日期以日目錄內的 `DaySeal.txt`（內容 `VisionPro.Results.DaySeal/1`）持久標記。標記存在但必要的 `Inspection.csv.retained.zip` 或 `Measurements.csv.retained.zip` 遺失、標記內容損壞，或無標記的舊封存日其日 CSV 與留存 ZIP 皆不完整時，該日一律視為不可寫入（拒絕新增、回填與整筆清除），健康檢查回報損毀。整筆清除以套用當下的 UTC 日期重新計算預覽，與管理員確認的預覽集合不一致即拒絕；逐筆寫入稽核，中斷時回報已提交數量並使舊預覽失效。Log 清理與封存套用後寫入 Application Log 摘要。儲存路徑任一元件含 `~` 時一律拒絕（保守的 8.3 短名防護；名稱本身含 `~` 的合法路徑也會被拒）。

歷史 `pruned="true"` / `prunedAt` 僅表示既有 OK/NG 影像曾遭裁切；不得用來略過仍存在原圖的 hash 驗證。實際無原圖或封存才呈現 Pruned、回傳 null 並禁止重檢。未標記缺失、非法欄位或內容雜湊不符一律視為完整性錯誤；Record.xml、CSV 與原始雜湊不得改寫。

### 維護設定

`Config/StorageMaintenance.xml` 為唯一容量與自動備份設定（StorageMaintenance version=1），包含 WarningMiB、MinimumMiB、AutoBackupEnabled、DestinationDirectory、IntervalHours、RetryMinutes。預設 5120/1024 MiB、停用、24 小時／15 分鐘重試。目的地需為資料根外的獨立普通目錄。`Config/AutoBackupStatus.xml` 保存設定 fingerprint、嘗試、成功時間及備份路徑。AutoBackupCoordinator 在維護就緒邊界執行完整備份；不自動刪除舊備份。分類 Log 期限另存 `Config/LogRetention.xml`。

### 完整資料根 ZIP

`DataRootBackup` 使用 `DataRootManifest.xml` 清單與 `Data/` 相對路徑。限定 Config、Recipes、Subflows、Calibration、PlanarCalibration、AI、OCR、Camera、Communication、Recovery、Results、Logs、Licenses、MultiCameraGroups。逐項長度、SHA-256、路徑與普通檔案型態驗證；來源須靜止、權限有效且無未完成交易，鎖定、變動或不完整資料不產生成功備份。不略過必要資料、不接受部分備份。重新解開暫存 ZIP、逐項驗證與各儲存庫健康驗證後才原子發布；還原先在隔離目錄驗證，再原子移入全新目錄，不覆寫生產根。多相機完整校驗涵蓋所有 committed 群組，不使用 History 顯示上限。

### SPC 規格

每個 Recipe 的規格保存於 `Config/Specifications/<recipeId:N>.xml`。根節點為 `<CapabilitySpecifications schemaVersion="1" recipeId="<Recipe GUID 的 N 格式>">`。每個 `<Specification>` 子元素依序為 `RecipeVersion`、`RecipeHash`、`ToolId`、`ToolName`、`Measurement`、`Unit`、`LowerLimit`、`UpperLimit`、`MeasurementConditions`、`ConditionsConfirmed`、`ProcessStable`、`DistributionSuitable`、`SubgroupMode`、`SubgroupWindowMinutes`、`SubgroupAnchorUtc`。`LowerLimit` 與 `UpperLimit` 可各自省略，但至少須有一項；`SubgroupWindowMinutes` 與 `SubgroupAnchorUtc` 僅在 `SubgroupMode=ByTimeWindow` 時寫入，其他模式省略。XML 禁止 DTD，單檔大小上限為 4 MiB；每個 Recipe 檔案以原子寫入更新。`QualityStatisticsCsv` 的 `Capability.csv` 最後一欄為 `UnassignedSubgroupCount`。

**通訊**：JSON 只用於 TCP wire（8 KiB 上限、newline 分隔）；Recovery/Requests 的 XML journal 保存原始 wire 識別/內容、結果及 ACK，重啟時未完成請求標記中斷，不假定已成功。Modbus localhost 使用 MBAP 二進位封包（0x03/0x06/0x10）、序號與 ACK，獨立 journal scope；無外部 PLC/MES。

**安全帳號與稽核（Users.xml version 2）**：根節點為 `<security version="2" initialized="true|false" auditHead="<64 位大寫 SHA-256 十六進位>" auditCount="<稽核鏈總行數>" auditAclStatus="...">`，含 `<users>`，以及中斷交易時可選的 `<auditPending occurred_at="..." actor="..." action="..." target="..." outcome="..."/>` 或 `<auditCompactionPending head="..." count="..."/>`。`auditAclStatus` 成功值為 `已保護`；套用失敗時使用 `未能套用＋原因：...`，替換後 ACL 還原失敗時使用 `ACL 還原失敗：...`。非成功狀態的 `Load` 會先重套正式 DACL 並讀回驗證；驗證失敗會保留狀態並拒絕後續交易。`auditHead`、`auditCount` 對應 sidecar 最後一行及總行數。舊版 version 1（稽核內嵌於 `<audit>`）在首次載入時自動遷移：先重建並驗證 sidecar，再原子寫入 version 2；既有 sidecar 與內嵌稽核不一致時拒絕而不覆寫。

**Users.audit.log**：同目錄 UTF-8 無 BOM、每行 LF 結尾。每行為 `VPA1<TAB>prevHash<TAB>hash<TAB>Base64URL(occurred_at)<TAB>Base64URL(actor)<TAB>Base64URL(action)<TAB>Base64URL(target)<TAB>Base64URL(outcome)`（實際各欄位依固定順序編碼）。`hash = SHA-256(prevHash 的 32-byte 二進位值 || 各欄位依序的 little-endian 32-bit UTF-8 位元組長度 || 該欄位 UTF-8 位元組)`。鏈以零雜湊前置的 genesis、migration 或 compaction marker 開始。正式 DACL 僅含 SYSTEM 與 BUILTIN\Administrators 的 FullControl，以及 Authenticated Users 的 Read、AppendData、Synchronize。`File.Move` 首次建立時只暫授暫存檔 Delete；`File.Replace` 僅對暫存檔與目標檔暫授實測所需的 `Delete | WriteData | WriteExtendedAttributes | WriteAttributes`，完成後立即重套正式 DACL。雜湊鏈可偵測竄改與截斷，但不代表資料目錄管理者無法替換或重算檔案。一般附加只寫一行並落盤，成本不隨稽核筆數成長；`VerifyAuditIntegrity` 串流重算整條鏈；`CompactAudit` 僅 Administrator 可呼叫，移除期限外的一般記錄並以 compaction marker 記錄（維護視窗以 365 天呼叫）；稽核匯出 `Users-audit.csv` 欄位順序為 `occurred_at,actor,action,target,outcome`。

**授權**：License.xml 為嚴格 canonical UTF-8 XML、P-256 簽章，編譯內建公鑰；不應編輯。權限資料應依 OS ACL 保護。

**Log**：Application/Inspection/Communication/Alarm/Camera/Audit 分類，20 MiB 滾動、30 天/120 檔限制、4096 buffer 且滿時阻塞、記錄寫入失敗計數。結果與診斷保留策略不同：資料維護提供滾動 Log 依 `RetentionPolicy` 清理、原圖與 CSV 無損封存（見「原圖／CSV 無損封存與歷史影像狀態」）與全資料根 ZIP 備份；Log 清理逐層拒絕資料根、`Logs`、類別目錄或檔案的 reparse point，套用後寫入 Application Log 摘要；稽核檔、Record.xml、逐筆與每日 CSV 及 Recipes/published 歷史不因一般清理刪除。build-lock.json、global.json、SBOM/bom.json、build-manifest.json 為開發/發行中繼資料，不是產品參數。
