# 檔案儲存契約（當前實作）

資料根為 `%ProgramData%\VisionPro`（Program.cs CommonApplicationData）；正式資料與程式安裝目錄分離。下列是實際布局，不是 todo.md 的理想目錄假設。

```text
VisionPro/
  Config/Users.xml
  Recipes/drafts/<recipeId:N>.xml
  Recipes/published/<recipeId:N>/<version:D8>.xml
  Calibration/<calibrationId:N>/<version>.xml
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

**校正**：Calibration XML envelope 內含模型、每張樣本檔名/SHA-256/重投影誤差、建立及到期時間、版本；原圖不內嵌。不可變版本以雜湊驗證。只允許同尺寸 8-bit 去畸變預覽，未綁定正式 Recipe。

**結果**：ResultRepository 以檔案鎖及程序內 gate 序列化交易。先在 _pending 內寫 Journal、Record/影像/CSV 及 SHA-256 manifest；發布索引及目錄、日 CSV；中斷啟動依 journal 回復或隔離。Record.xml 及逐工件檔案為真值，日 CSV 可重建，不可人工修改 CSV 取代結果。重複 RequestId 被拒絕。空間不足（影像估算加 64 MiB 保留量）拒絕寫入；不可據此推論已驗收實際磁碟耗盡。

```csv
RecordId,Timestamp,SerialNumber,LotNumber,CameraId,FrameId,RequestId,RecipeId,RecipeVersion,RecipeHash,Result,CycleTimeMs,DefectCount,ErrorCode,ImagePath,Detail,Actor,Machine,Algorithm,Source,SourceHash,TriggerId,FrameTimestamp,PixelFormat,Width,Height,Stride
```
```csv
RecordId,ToolId,ToolName,ToolVersion,Measurement,Value,Unit,LowerLimit,UpperLimit,Result
```
CSV 以 UTF-8、InvariantCulture 數值及 ISO 8601 時間、正確引號轉義；缺少明確規格不可假造上下限。Results/Layout.txt 識別 `VisionPro.Results/2`，Record.xml format=2。舊 layout 1 不相容且拒絕載入，不自動遷移或刪除；保留舊資料及獨立備份。檔案驗證可用 ResultRepository.CheckHealth；備份 ZIP 含 BackupManifest.xml 並重新 SHA-256 驗證；Restore 僅輸出獨立新目錄並檢查健康；History 已提供管理員入口，不直接覆蓋生產根，也不等於完整資料根還原。

**通訊**：JSON 只用於 TCP wire（8 KiB 上限、newline 分隔）；Recovery/Requests 的 XML journal 保存原始 wire 識別/內容、結果及 ACK，重啟時未完成請求標記中斷，不假定已成功。Modbus localhost 使用 MBAP 二進位封包（0x03/0x06/0x10）、序號與 ACK，獨立 journal scope；無外部 PLC/MES。

**安全**：Users.xml 存帳號、加鹽雜湊及 audit；鎖與原子替換；XML parser 禁 DTD/外部實體。License.xml 為嚴格 canonical UTF-8 XML、P-256 簽章，編譯內建公鑰；不應編輯。權限資料應依 OS ACL 保護。XML 稽核長期成長與輪替仍須驗收。

**Log**：Application/Inspection/Communication/Alarm/Camera/Audit 分類，20 MiB 滾動、30 天/120 檔限制、4096 buffer 且滿時阻塞、記錄寫入失敗計數。結果與診斷保留策略不同，尚無完整結果自動保留/刪除服務。build-lock.json、global.json、SBOM/bom.json、build-manifest.json 為開發/發行中繼資料，不是產品參數。
