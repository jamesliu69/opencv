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

**Recipe**：RecipeXml XML envelope 含配方 payload、工具參數、可選 Base64 GoldenSample、SHA-256；以 `recipe-schema.xsd` 驗證結構。保存草稿使用暫存、Flush、替換並留 .bak；發布單調版本、不可覆寫，匯出 .vrecipe 為 XML，匯入建立新 Recipe/Tool GUID。舊 JSON 格式不作正式相容路徑。

**校正**：Calibration XML envelope 內含模型、每張樣本檔名/SHA-256/重投影誤差、建立及到期時間、版本；原圖不內嵌。不可變版本以雜湊驗證；payload `format` 維持 1，另含兩個選擇性元素：`<MetricScale>`（`MillimetersPerPixel`、`KnownLengthMillimeters`、`MeasuredLengthPixels`、選擇性 `Note`）與 `<FixtureFrame>`（`OriginXPixels`、`OriginYPixels`、選擇性 `Note`）。SHA-256 涵蓋這些元素。

Recipe payload 在所有工具皆為單一 ROI 時維持 SchemaVersion 1（XML 位元組與 hash 不變）；任一工具含 2 個以上 ROI 時整份 payload 寫成 SchemaVersion 2，該工具以 `<Regions><Region/>…</Regions>`（依序 2–64 個）取代 `<Region>`，兩者不得並存；讀取器接受 1/2，v2 必須至少含一個多 ROI 工具，且不得默默只取第一個 ROI。payload 另以選擇性 `<Calibration id="N 格式 GUID" version="整數"/>` 參照校正版本；草稿可帶參照，發布時必須解析成功且版本於效期內，否則拒絕；載入已發布配方時同樣 fail-closed。綁定後 Runtime 對候選影像與 GoldenSample 皆先去畸變再執行全部工具（只允許同尺寸 8-bit）；過期、未生效、尺寸或位元深度不符時該次檢測為 ERROR，不回 OK。TemplateLocation 與 Caliper 的量測在 px 之外並陳 mm 與夾具座標（=(像素−原點)×尺度，Y 向下），OK/NG 門檻仍以 px 判定。持久化的 Source 為原始影格、Overlay 為去畸變後幾何，對齊顯示需以配方綁定的校正重建。mm 值只是尺度換算，不代表微米級實際量測精度。

**結果**：ResultRepository 以檔案鎖及程序內 gate 序列化交易。先在 _pending 內寫 Journal、Record/影像/CSV 及 SHA-256 manifest；發布索引及目錄、日 CSV；中斷啟動依 journal 回復或隔離。Record.xml 及逐工件檔案為真值，日 CSV 可重建，不可人工修改 CSV 取代結果。重複 RequestId 被拒絕。空間不足（影像估算加 64 MiB 保留量）拒絕寫入；不可據此推論已驗收實際磁碟耗盡。

```csv
RecordId,Timestamp,SerialNumber,LotNumber,CameraId,FrameId,RequestId,RecipeId,RecipeVersion,RecipeHash,Result,CycleTimeMs,DefectCount,ErrorCode,ImagePath,Detail,Actor,Machine,Algorithm,Source,SourceHash,TriggerId,FrameTimestamp,PixelFormat,Width,Height,Stride
```
```csv
RecordId,ToolId,ToolName,ToolVersion,Measurement,Value,Unit,LowerLimit,UpperLimit,Result
```
CSV 以 UTF-8、InvariantCulture 數值及 ISO 8601 時間、正確引號轉義；缺少明確規格不可假造上下限。Results/Layout.txt 識別 `VisionPro.Results/2`，Record.xml format=2。舊 layout 1 不相容且拒絕載入，不自動遷移或刪除；保留舊資料及獨立備份。檔案驗證可用 ResultRepository.CheckHealth；備份 ZIP 含 BackupManifest.xml 並重新 SHA-256 驗證；Restore 僅輸出獨立新目錄並檢查健康；History 已提供管理員入口，不直接覆蓋生產根，也不等於完整資料根還原；全資料根備份見下方「維護設定」與「全資料根 ZIP 備份清單」。

### 結果影像裁切與 Manifest

每筆檢測目錄的 `Manifest.xml` 使用 `<Manifest format="1">` 根節點，並以
`<File name="..." sha256="..."/>` 列出 Record、逐筆 CSV 及可選影像檔案。
Manifest 不將自己列為受雜湊項目。

保留期限清理只可裁切 OK/NG 結果的來源影像與疊圖。清理先原子更新
Manifest，再嘗試刪除影像；對應 `<File>` 保留原始 SHA-256，並標記：

```xml
<File name="Source.png"
      sha256="原始影像 SHA-256"
      pruned="true"
      prunedAt="2026-11-29T09:00:00.0000000+00:00" />
```

`prunedAt` 必須是可 round-trip 解析的 UTC 時間。只有 `pruned="true"` 項目
可以省略實體影像；未標記裁切的檔案缺失仍視為資料完整性錯誤。Manifest
只能將來源影像或 `Overlay.png` 標記為 pruned。Record.xml、逐筆
Inspection.csv／Measurements.csv 及每日 CSV 投影不因影像清理刪除。
讀取已標記 pruned 的來源影像或疊圖會回傳 null，檢測紀錄仍可查詢及驗證。

裁切逐筆取得並釋放 `Results/Storage.lock`，與線上檢測寫入共用同一把鎖；驗證失敗或被佔用的紀錄保留不動並列為略過。僅 Administrator 可執行；Plan 僅預覽。整筆檢測紀錄（Record.xml 與 CSV）到期刪除為待決產品決策，現行版本不刪除任何檢測紀錄資料。

一般查詢以 `verifyAll: false` 載入紀錄，不會逐筆確認未標記裁切的影像是否仍存在；影像被外部移除時該紀錄仍會出現在查詢結果，但讀取影像會失敗，`CheckHealth`（全量驗證）會回報完整性錯誤。

### 維護設定

每日備份設定以 UTF-8 XML 原子保存於 `Config/Maintenance.xml`：

```xml
<MaintenanceSettings format="1">
  <AutomaticBackup enabled="false"
                   localTime="02:00"
                   destinationDirectory=""
                   retentionCount="14" />
  <RetentionPolicy applicationLogDays="90"
                   inspectionLogDays="180"
                   cameraLogDays="90"
                   communicationLogDays="90"
                   alarmLogDays="365"
                   auditLogDays="365"
                   okImageDays="7"
                   ngImageDays="180"
                   inspectionCsvDays="365"
                   measurementCsvDays="365" />
</MaintenanceSettings>
```

`localTime` 使用本機時區的 `HH:mm`。啟用自動備份時，目的地必須為完整本機磁碟路徑；同一資料根下的目的地只允許位於 `Backup`。設定中的 Audit 與 CSV 保留天數不代表一般清理會刪除稽核資料或檢測 CSV；Audit 天數只供管理員在維護視窗執行稽核壓縮時使用。自動備份由主視窗每分鐘的計時器檢查：到達設定本機時間後補做當日備份，檢測工作進行中暫緩，失敗 30 分鐘後重試；當日備份已存在時重新做 SHA-256 驗證而不覆寫，舊備份只在新備份建立成功後依保留份數清理。

### 全資料根 ZIP 備份清單

ZIP 以 `manifest.xml` 為根目錄清單項目，資料檔案放在 `data/` 下，路徑相對於資料根：

```xml
<DataRootBackup format="1" createdUtc="2026-11-29T09:00:00.0000000+00:00">
  <Files>
    <File path="Config/Users.xml"
          entry="data/Config/Users.xml"
          length="123"
          sha256="檔案 SHA-256"
          volatile="false" />
  </Files>
  <Skipped>
    <Item path="Logs/Application/example.txt" reason="檔案無法讀取" />
  </Skipped>
</DataRootBackup>
```

`length` 為原始檔案位元組數；每項備份檔都以 SHA-256 驗證。
`volatile="true"` 表示檔案在備份期間持續變動；稽核鏈檔會重試一次，
仍變動時以最後擷取內容納入並標記 volatile。不能納入 ZIP 的檔案列在
`Skipped`，不列入 `Files`。驗證與還原會檢查清單、ZIP 路徑、檔案長度及
逐檔 SHA-256；還原只發布到與作用中資料根分離的新目錄。

`Skipped/Item` 另帶 `kind="expected"` 或 `kind="unexpected"`。鎖檔（`.lock`、
`.lock.txt`）、原子寫入暫存（`.tmp`、`.stage`）、`Backup\` 下的 ZIP、
`Recovery\` 下符合暫存名稱規則的項目、本次輸出的 ZIP 與暫存檔，以及
reparse point 屬預期略過，只計數不視為失敗。其他未能列舉、讀取或穩定複製的
資料屬非預期略過：自動備份回報 `Succeeded=false`、Reason 與 Problems 列出
相對路徑與原因，維護視窗同時顯示兩類數量。

自動備份的保留清理只刪除 `manifest.xml` 根節點可驗證為
`<DataRootBackup format="1">` 的應用程式備份；同名但無法驗證的 ZIP 保留並列入
問題。當日備份已存在且驗證通過時仍會執行保留清理。備份的資料根、還原的作用中
資料根、還原目的地與其現存祖先任一為 reparse point 時，操作拒絕。

### SPC 規格

每個 Recipe 的規格保存於 `Config/Specifications/<recipeId:N>.xml`。根節點為 `<CapabilitySpecifications schemaVersion="1" recipeId="<Recipe GUID 的 N 格式>">`。每個 `<Specification>` 子元素依序為 `RecipeVersion`、`RecipeHash`、`ToolId`、`ToolName`、`Measurement`、`Unit`、`LowerLimit`、`UpperLimit`、`MeasurementConditions`、`ConditionsConfirmed`、`ProcessStable`、`DistributionSuitable`、`SubgroupMode`、`SubgroupWindowMinutes`、`SubgroupAnchorUtc`。`LowerLimit` 與 `UpperLimit` 可各自省略，但至少須有一項；`SubgroupWindowMinutes` 與 `SubgroupAnchorUtc` 僅在 `SubgroupMode=ByTimeWindow` 時寫入，其他模式省略。XML 禁止 DTD，單檔大小上限為 4 MiB；每個 Recipe 檔案以原子寫入更新。`QualityStatisticsCsv` 的 `Capability.csv` 最後一欄為 `UnassignedSubgroupCount`。

**通訊**：JSON 只用於 TCP wire（8 KiB 上限、newline 分隔）；Recovery/Requests 的 XML journal 保存原始 wire 識別/內容、結果及 ACK，重啟時未完成請求標記中斷，不假定已成功。Modbus localhost 使用 MBAP 二進位封包（0x03/0x06/0x10）、序號與 ACK，獨立 journal scope；無外部 PLC/MES。

**安全帳號與稽核（Users.xml version 2）**：根節點為 `<security version="2" initialized="true|false" auditHead="<64 位大寫 SHA-256 十六進位>" auditCount="<稽核鏈總行數>" auditAclStatus="...">`，含 `<users>`，以及中斷交易時可選的 `<auditPending occurred_at="..." actor="..." action="..." target="..." outcome="..."/>` 或 `<auditCompactionPending head="..." count="..."/>`。`auditAclStatus` 成功值為 `已保護`；套用失敗時使用 `未能套用＋原因：...`，替換後 ACL 還原失敗時使用 `ACL 還原失敗：...`。非成功狀態的 `Load` 會先重套正式 DACL 並讀回驗證；驗證失敗會保留狀態並拒絕後續交易。`auditHead`、`auditCount` 對應 sidecar 最後一行及總行數。舊版 version 1（稽核內嵌於 `<audit>`）在首次載入時自動遷移：先重建並驗證 sidecar，再原子寫入 version 2；既有 sidecar 與內嵌稽核不一致時拒絕而不覆寫。

**Users.audit.log**：同目錄 UTF-8 無 BOM、每行 LF 結尾。每行為 `VPA1<TAB>prevHash<TAB>hash<TAB>Base64URL(occurred_at)<TAB>Base64URL(actor)<TAB>Base64URL(action)<TAB>Base64URL(target)<TAB>Base64URL(outcome)`（實際各欄位依固定順序編碼）。`hash = SHA-256(prevHash 的 32-byte 二進位值 || 各欄位依序的 little-endian 32-bit UTF-8 位元組長度 || 該欄位 UTF-8 位元組)`。鏈以零雜湊前置的 genesis、migration 或 compaction marker 開始。正式 DACL 僅含 SYSTEM 與 BUILTIN\Administrators 的 FullControl，以及 Authenticated Users 的 Read、AppendData、Synchronize。`File.Move` 首次建立時只暫授暫存檔 Delete；`File.Replace` 僅對暫存檔與目標檔暫授實測所需的 `Delete | WriteData | WriteExtendedAttributes | WriteAttributes`，完成後立即重套正式 DACL。雜湊鏈可偵測竄改與截斷，但不代表資料目錄管理者無法替換或重算檔案。一般附加只寫一行並落盤，成本不隨稽核筆數成長；`VerifyAuditIntegrity` 串流重算整條鏈；`CompactAudit` 僅 Administrator 可呼叫，移除期限外的一般記錄並以 compaction marker 記錄（維護視窗以 365 天呼叫）；稽核匯出 `Users-audit.csv` 欄位順序為 `occurred_at,actor,action,target,outcome`。

**授權**：License.xml 為嚴格 canonical UTF-8 XML、P-256 簽章，編譯內建公鑰；不應編輯。權限資料應依 OS ACL 保護。

**Log**：Application/Inspection/Communication/Alarm/Camera/Audit 分類，20 MiB 滾動、30 天/120 檔限制、4096 buffer 且滿時阻塞、記錄寫入失敗計數。結果與診斷保留策略不同：資料維護提供滾動 Log 依 `RetentionPolicy` 清理、結果影像裁切（見「結果影像裁切與 Manifest」）與全資料根 ZIP 備份；Log 清理逐層拒絕資料根、`Logs`、類別目錄或檔案的 reparse point，套用後寫入 Application Log 摘要；稽核檔、Record.xml、逐筆與每日 CSV 及 Recipes/published 歷史不因一般清理刪除。build-lock.json、global.json、SBOM/bom.json、build-manifest.json 為開發/發行中繼資料，不是產品參數。
