# AI 空間標註與離線評估

適用於已匯入且版本鎖定的 ONNX 物件偵測或語意分割模型。資料集僅在本機處理；評估使用者須確認樣本與標註獨立、合法，且沒有用測試資料調整門檻。這是指定模型及指定資料集的結果，不是模型訓練、量產光學驗收或客戶精度保證。

## 物件偵測

資料夾包含 truth.xml 與 images 子資料夾；XML 須完整列出每張圖片。框座標是原圖像素邊界，class 為模型宣告的零起算類別索引。負樣本應明確列出 Sample 而不含 Box。

```xml
<SpatialTruth version="1" task="ObjectDetection">
  <Sample file="part.png" width="640" height="480">
    <Box class="0" x="10" y="20" width="30" height="40"/>
  </Sample>
  <Sample file="negative.png" width="640" height="480"/>
</SpatialTruth>
```

偵測配對採同類別一對一、IoU >= 0.50。TP/FP/FN、Precision、Recall 依操作門檻統計；AP50 依 NMS 後的非零分數預測排序及精確率包絡積分，mAP50 不平均沒有真值的類別。未定義指標不填造數值。

## 語意分割

資料夾包含 truth.xml、images 與 masks 子資料夾。

```xml
<SpatialTruth version="1" task="SemanticSegmentation">
  <Sample file="part.png" width="640" height="480">
    <Mask file="part.csv"/>
  </Sample>
</SpatialTruth>
```

遮罩 CSV 使用 UTF-8 無 BOM，每格是整數類別索引，列數及欄數須精確對應模型輸出網格；不得用原圖大小的遮罩任意縮放。無信心預測列入錯誤。報告包含各類別 IoU、mIoU、Pixel Accuracy；無真值且無預測的類別 IoU 未定義。

## 操作與限制

在工程設定的 AI 模型管理，選擇已驗證版本及「評估」，依對話框選擇資料集、信心與 NMS 門檻（依任務），確認真值與授權。報告可複製，包含模型、真值清單、各圖及遮罩 SHA-256、實測推論耗時。使用者應將報告另存於正式驗收紀錄。

一次最多 1000 張圖、總編碼資料 4 GiB、每圖最多 4096 真值框、總偵測框數 100000、分割總格數 1 億。拒絕缺少、重複、未知檔案及錯誤尺寸、越界、非法類別或連結路徑。所有限制均用來避免靜默漏評資料；超限需分成不同評估批次，不能把各批 mAP 直接平均為整體 mAP。
